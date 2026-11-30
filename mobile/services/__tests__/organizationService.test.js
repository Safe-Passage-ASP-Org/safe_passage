jest.mock('../AuthService', () => ({
  getToken: jest.fn(),
}));

jest.mock('../DeviceSigningService', () => ({
  getApprovalDeviceId: jest.fn(),
}));

const { getToken } = require('../AuthService');
const { getApprovalDeviceId } = require('../DeviceSigningService');
const {
  getOrganizations,
  lookupOrganizationUser,
  lookupOrganizationInvitee,
  inviteOrganizationMember,
  respondToOrganizationInvitation,
  changeOrganizationMemberRole,
  removeOrganizationMember,
} = require('../OrganizationService');
const { MOBILE_APPLICATION_ID } = require('../../config');

describe('OrganizationService', () => {
  beforeEach(() => {
    jest.clearAllMocks();
    getToken.mockResolvedValue('jwt-token');
    getApprovalDeviceId.mockResolvedValue('enrolled-device');
    global.fetch = jest.fn();
  });

  it('lists only the organizations returned for the signed-in account using auth and device headers', async () => {
    const organizations = [{ id: 'org-1', name: 'Northwind', membershipRole: 'Member' }];
    global.fetch.mockResolvedValue({ ok: true, status: 200, json: async () => organizations });

    await expect(getOrganizations()).resolves.toEqual(organizations);

    expect(global.fetch).toHaveBeenCalledWith(
      expect.stringContaining('/api/organizations'),
      expect.objectContaining({
        headers: expect.objectContaining({
          Authorization: 'Bearer jwt-token',
          'X-Application-Id': MOBILE_APPLICATION_ID,
          'X-Device-Id': 'enrolled-device',
        }),
      }),
    );
  });

  it('sends invitation and membership actions to the authenticated organization routes', async () => {
    global.fetch.mockResolvedValue({ ok: true, status: 204, json: async () => null });

    await inviteOrganizationMember('org-1', 'user-2', 'Member');
    await respondToOrganizationInvitation('org-1', true);
    await changeOrganizationMemberRole('org-1', 'user-2', 'Manager');
    await removeOrganizationMember('org-1', 'user-2');

    expect(global.fetch.mock.calls.map(([url, options]) => [url, options.method])).toEqual([
      [expect.stringContaining('/api/organizations/org-1/invitations'), 'POST'],
      [expect.stringContaining('/api/organizations/org-1/invitations/accept'), 'POST'],
      [expect.stringContaining('/api/organizations/org-1/members/user-2/role'), 'PUT'],
      [expect.stringContaining('/api/organizations/org-1/members/user-2'), 'DELETE'],
    ]);
    expect(JSON.parse(global.fetch.mock.calls[0][1].body)).toEqual({ userId: 'user-2', role: 'Member' });
    expect(JSON.parse(global.fetch.mock.calls[2][1].body)).toEqual({ role: 'Manager' });
  });

  it('resolves exact usernames or emails through the permission-scoped lookup routes', async () => {
    const account = { userId: 'user-2', username: 'alex', email: 'alex@example.test', fullName: 'Alex' };
    global.fetch.mockResolvedValue({ ok: true, status: 200, json: async () => account });

    await expect(lookupOrganizationUser('alex')).resolves.toEqual(account);
    await expect(lookupOrganizationInvitee('org-1', 'alex@example.test')).resolves.toEqual(account);

    expect(global.fetch.mock.calls.map(([url, options]) => [url, options.method])).toEqual([
      [expect.stringContaining('/api/organizations/user-lookup'), 'POST'],
      [expect.stringContaining('/api/organizations/org-1/user-lookup'), 'POST'],
    ]);
    expect(JSON.parse(global.fetch.mock.calls[0][1].body)).toEqual({ identifier: 'alex' });
    expect(global.fetch.mock.calls[1][1].headers).toEqual(expect.objectContaining({
      Authorization: 'Bearer jwt-token',
      'X-Application-Id': MOBILE_APPLICATION_ID,
      'X-Device-Id': 'enrolled-device',
    }));
  });

  it('reports missing enrolled-device authentication clearly', async () => {
    getApprovalDeviceId.mockResolvedValue(null);

    await expect(getOrganizations()).rejects.toThrow('Sign in on an enrolled device');
    expect(global.fetch).not.toHaveBeenCalled();
  });

  it('translates authorization and validation responses into readable errors', async () => {
    global.fetch
      .mockResolvedValueOnce({ ok: false, status: 403, json: async () => ({ message: 'Only owners can edit this organization.' }) })
      .mockResolvedValueOnce({ ok: false, status: 400, json: async () => ({ errors: { Name: ['Organization name is required.'] } }) });

    await expect(getOrganizations()).rejects.toThrow('Only owners can edit this organization.');
    await expect(getOrganizations()).rejects.toThrow('Organization name is required.');
  });

  it('reports network failures without clearing the stored session', async () => {
    global.fetch.mockRejectedValue(new Error('offline'));

    await expect(getOrganizations()).rejects.toThrow('Check your connection');
    expect(getToken).toHaveBeenCalled();
  });
});
