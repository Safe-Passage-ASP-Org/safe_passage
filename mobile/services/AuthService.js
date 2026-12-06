import * as SecureStore from './DeviceStorage';
import { BASE_URL, getApplicationHeaders } from '../config';
import { bindSigningKeyToAccount, getUserIdFromToken, signDeviceLogin, storeApprovalDeviceId } from './DeviceSigningService';

const TOKEN_KEY = 'auth_token';

/**
 * Logs in with username/password against the backend.
 * Stores the returned access token in SecureStore when MFA is not required.
 * Throws an Error with a user-friendly message on failure.
 * @param {string} username
 * @param {string} password
 * @param {string} deviceId
 * @returns {Promise<{accessToken?: string, mfaRequired: boolean, sessionToken?: string}>}
 */
export async function login(username, password, deviceId) {
  await SecureStore.deleteItemAsync(TOKEN_KEY);
  const deviceSignatureTimestamp = Date.now();
  const deviceSignature = await signDeviceLogin(deviceId, deviceSignatureTimestamp, username);

  let response;
  try {
    response = await fetch(`${BASE_URL}/api/auth/login`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...getApplicationHeaders(deviceId) },
      body: JSON.stringify({ username, password, deviceId, deviceSignature, deviceSignatureTimestamp }),
    });
  } catch (networkError) {
    throw new Error('Cannot reach the server. Check your connection.');
  }

  const data = await response.json().catch(() => ({}));

  if (!response.ok) {
    throw new Error(data.detail ?? data.title ?? 'Login failed. Please try again.');
  }

  const accessToken = data.accessToken ?? data.token;
  if (accessToken) {
    const accountId = getUserIdFromToken(accessToken);
    if (accountId) await bindSigningKeyToAccount(username, accountId);
    await saveAccessToken(accessToken);
  }
  // ApprovalDeviceId identifies the other trusted phone selected for this
  // sign-in challenge. Keep this app's own device ID for future approvals.
  await storeApprovalDeviceId(deviceId);

  return data;
}

export async function getMfaStatus(sessionToken, signal, deviceId) {
  let response;
  try {
    response = await fetch(
      `${BASE_URL}/api/auth/mfa/status/${encodeURIComponent(sessionToken)}`,
      { headers: { Accept: 'application/json', ...getApplicationHeaders(deviceId) }, signal },
    );
  } catch (networkError) {
    if (networkError.name === 'AbortError') throw networkError;
    throw new Error('Cannot reach the server while checking sign-in approval.');
  }

  const data = await response.json().catch(() => ({}));
  if (!response.ok) {
    throw new Error(data.detail ?? data.title ?? 'Could not check sign-in approval.');
  }

  return data;
}

export async function fetchPendingMfaRequests(deviceId) {
  const token = await getToken();
  if (!token) return [];

  try {
    const response = await fetch(`${BASE_URL}/api/auth/mfa/pending`, {
      headers: {
        Accept: 'application/json',
        Authorization: `Bearer ${token}`,
        ...getApplicationHeaders(deviceId),
      },
    });
    if (!response.ok) return [];
    const data = await response.json();
    return Array.isArray(data) ? data : [];
  } catch {
    return [];
  }
}

export async function saveAccessToken(accessToken) {
  if (!accessToken) throw new Error('The server did not return an access token.');
  await SecureStore.setItemAsync(TOKEN_KEY, accessToken);
}

/**
 * Retrieves the stored JWT token from SecureStore.
 * Returns null if no token is stored.
 * @returns {Promise<string|null>}
 */
export async function getToken() {
  try {
    return await SecureStore.getItemAsync(TOKEN_KEY);
  } catch {
    return null;
  }
}

/**
 * Checks the stored session with the API. A revoked or expired token receives 401
 * and is cleared; network errors leave the session intact for the next retry.
 * @returns {Promise<boolean>}
 */
export async function validateSession() {
  const token = await getToken();
  if (!token) return false;

  try {
    const deviceId = await getApprovalDeviceId();
    const response = await fetch(`${BASE_URL}/api/profile`, {
      headers: {
        Accept: 'application/json',
        Authorization: `Bearer ${token}`,
        ...getApplicationHeaders(deviceId),
      },
    });
    if (response.status === 401) {
      await logout();
      return false;
    }
  } catch {
    // Keep the session during a temporary network outage and retry later.
  }

  return true;
}

/**
 * Clears the stored JWT token from SecureStore (logout).
 */
export async function logout() {
  try {
    await SecureStore.deleteItemAsync(TOKEN_KEY);
  } catch {
    // Best-effort — ignore errors on logout
  }
}
