import { getToken } from './AuthService';
import { getApprovalDeviceId } from './DeviceSigningService';
import { BASE_URL, getApplicationHeaders } from '../config';

async function request(path, { method = 'GET', body } = {}) {
  const [token, deviceId] = await Promise.all([getToken(), getApprovalDeviceId()]);
  if (!token || !deviceId) {
    throw new Error('Sign in on an enrolled device to access organizations.');
  }

  let response;
  try {
    response = await fetch(`${BASE_URL}${path}`, {
      method,
      headers: {
        Accept: 'application/json',
        ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        Authorization: `Bearer ${token}`,
        ...getApplicationHeaders(deviceId),
      },
      ...(body === undefined ? {} : { body: JSON.stringify(body) }),
    });
  } catch {
    throw new Error('Could not connect to Safe Passage. Check your connection and try again.');
  }

  let data = null;
  if (response.status !== 204) {
    data = await response.json().catch(() => null);
  }

  if (!response.ok) {
    const validationMessages = data?.errors && typeof data.errors === 'object'
      ? Object.values(data.errors).flat().filter(message => typeof message === 'string')
      : [];
    const serverMessage = data?.detail || data?.message || validationMessages.join(' ') || data?.title;
    const fallback = response.status === 401
      ? 'Your session is no longer valid. Sign in again.'
      : response.status === 403
        ? 'Organization access requires an active Pro subscription, or permission as a Safe Passage administrator.'
        : response.status === 404
          ? 'This organization or membership is no longer available.'
          : response.status === 409
            ? 'This change conflicts with the current organization membership.'
            : response.status === 400
              ? 'Check the organization details and try again.'
              : 'The organization request failed. Try again.';
    throw new Error(serverMessage || fallback);
  }

  return data;
}

export const getOrganizations = () => request('/api/organizations');

export const getOrganization = (organizationId) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}`);

export const getOrganizationMembers = (organizationId) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/members`);

export const lookupOrganizationUser = (identifier) =>
  request('/api/organizations/user-lookup', { method: 'POST', body: { identifier } });

export const lookupOrganizationInvitee = (organizationId, identifier) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/user-lookup`, {
    method: 'POST',
    body: { identifier },
  });

export const createOrganization = (name, description, ownerUserId) =>
  request('/api/organizations', {
    method: 'POST',
    body: { name, description, ownerUserId },
  });

export const updateOrganization = (organizationId, name, description) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}`, {
    method: 'PUT',
    body: { name, description },
  });

export const inviteOrganizationMember = (organizationId, userId, role = 'Member') =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/invitations`, {
    method: 'POST',
    body: { userId, role },
  });

export const respondToOrganizationInvitation = (organizationId, accept) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/invitations/${accept ? 'accept' : 'decline'}`, {
    method: 'POST',
  });

export const changeOrganizationMemberRole = (organizationId, userId, role) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/members/${encodeURIComponent(userId)}/role`, {
    method: 'PUT',
    body: { role },
  });

export const removeOrganizationMember = (organizationId, userId) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/members/${encodeURIComponent(userId)}`, {
    method: 'DELETE',
  });

export const leaveOrganization = (organizationId) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}/leave`, {
    method: 'POST',
  });

export const deactivateOrganization = (organizationId) =>
  request(`/api/organizations/${encodeURIComponent(organizationId)}`, {
    method: 'DELETE',
  });
