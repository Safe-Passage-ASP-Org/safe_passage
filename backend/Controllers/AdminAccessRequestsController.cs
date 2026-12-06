using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePassage.Api.Data;
using SafePassage.Api.Models;

namespace SafePassage.Api.Controllers;

[Authorize(Policy = "OperatorOrAdmin")]
[ApiController]
[Route("api/admin/access-requests")]
public sealed class AdminAccessRequestsController(ApplicationDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AdminAccessRequestSummary>>> GetAll(
        [FromQuery] string status = "Pending", CancellationToken cancellationToken = default)
    {
        var query = dbContext.ApplicationAccessRequests.AsNoTracking();
        if (string.Equals(status, "Reviewed", StringComparison.OrdinalIgnoreCase))
            query = query.Where(request => request.Status != "Pending");
        else if (!string.Equals(status, "All", StringComparison.OrdinalIgnoreCase))
            query = query.Where(request => request.Status == status);

        var requests = await query.OrderByDescending(request => request.RequestedAt)
            .Select(request => new AdminAccessRequestSummary(
                request.Id,
                request.ApplicationId,
                request.Application.Name,
                request.UserId,
                request.User.Username,
                request.User.Email,
                request.Status,
                request.Reason,
                request.RequestedAt,
                request.ReviewedAt,
                request.ReviewedByUserId == null ? null : dbContext.Users
                    .Where(reviewer => reviewer.Id == request.ReviewedByUserId)
                    .Select(reviewer => reviewer.FullName ?? reviewer.Username)
                    .FirstOrDefault(),
                request.DecisionNote))
            .ToListAsync(cancellationToken);
        return Ok(requests);
    }

    [HttpPost("{id:guid}/decision")]
    public async Task<ActionResult<AdminAccessRequestSummary>> Decide(
        Guid id, [FromBody] AccessRequestDecision? decision, CancellationToken cancellationToken)
    {
        if (decision is null)
            return BadRequest(new { message = "Decision payload is required." });
        if (decision.Approve)
            return StatusCode(StatusCodes.Status410Gone, new
            {
                message = "Safe Passage administrators no longer grant customer application access. Organization Owners and Managers connect applications."
            });
        if ((decision.Note?.Length ?? 0) > 1000)
            return BadRequest(new { message = "The decision note must be 1000 characters or fewer." });
        var actorClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(actorClaim, out var reviewerId)) return Unauthorized();
        if (!await dbContext.Users.AnyAsync(user => user.Id == reviewerId && user.IsActive, cancellationToken))
            return Unauthorized();

        var request = await dbContext.ApplicationAccessRequests
            .Include(candidate => candidate.Application)
            .Include(candidate => candidate.User)
            .SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        if (request is null) return NotFound();
        if (request.Status != "Pending")
            return Conflict(new { message = "This access request has already been reviewed." });
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        request.Status = "Denied";
        request.ReviewedByUserId = reviewerId;
        request.ReviewedAt = DateTimeOffset.UtcNow;
        request.DecisionNote = decision.Note?.Trim();
        dbContext.ActivityLogs.Add(new ActivityLog
        {
            Id = Guid.NewGuid(),
            UserId = reviewerId,
            Timestamp = DateTimeOffset.UtcNow,
            Action = "Application Access Request Denied",
            Resource = $"{request.User.Username} → {request.Application.Name}",
            Status = ActivityLogStatus.Denied
        });
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            return Conflict(new { message = "Another administrator has already reviewed this request." });
        }

        var reviewerName = await dbContext.Users.AsNoTracking()
            .Where(reviewer => reviewer.Id == reviewerId)
            .Select(reviewer => reviewer.FullName ?? reviewer.Username)
            .SingleOrDefaultAsync(cancellationToken);

        return Ok(new AdminAccessRequestSummary(
            request.Id, request.ApplicationId, request.Application.Name, request.UserId,
            request.User.Username, request.User.Email, request.Status, request.Reason,
            request.RequestedAt, request.ReviewedAt, reviewerName, request.DecisionNote));
    }

    public sealed record AccessRequestDecision(bool Approve, string? Note);
    public sealed record AdminAccessRequestSummary(
        Guid Id, Guid ApplicationId, string ApplicationName, Guid UserId, string Username,
        string Email, string Status, string Reason, DateTimeOffset RequestedAt,
        DateTimeOffset? ReviewedAt, string? ReviewerName, string? DecisionNote);
}
