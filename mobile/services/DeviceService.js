import * as Device from 'expo-device';
import * as Application from 'expo-application';
import { Platform } from 'react-native';
import { getToken } from './AuthService';
import { getApprovalDeviceId, getDeviceSigningPublicKey, getUserIdFromToken, signMfaApproval } from './DeviceSigningService';
import { BASE_URL, getApplicationHeaders } from '../config';

/**
 * Collects all available device telemetry from the current device.
 * Uses expo-device and expo-application for cross-platform compatibility.
 */
export async function collectDeviceTelemetry() {
  // Expo Application's platform IDs are native-only. Use a persistent browser
  // ID for the local web demo and keep native Android/iOS IDs unchanged.
  const deviceId = Platform.OS === 'android'
    ? Application.getAndroidId()
    : Platform.OS === 'ios'
      ? await Application.getIosIdForVendorAsync()
      : getBrowserDeviceId();

  // Build a mock hardware fingerprint from stable hardware properties
  const hardwareFingerprint = buildHardwareFingerprint();

  const isWeb = Platform.OS === 'web';
  const browserPlatform = isWeb
    ? (globalThis.navigator?.userAgentData?.platform || globalThis.navigator?.platform || 'Browser')
    : '';
  const os = isWeb
    ? `Web browser (${browserPlatform})`
    : `${Device.osName || (Platform.OS === 'android' ? 'Android' : 'iOS')} ${Device.osVersion || ''}`.trim();
  const deviceName = isWeb
    ? `${globalThis.navigator?.userAgentData?.brands?.[0]?.brand || 'Web'} browser`
    : Device.deviceName ?? (`${Device.manufacturer || ''} ${Device.modelName || 'Device'}`.trim() || 'Android Device');

  // Collect only posture signals supported by the current platform; leave unsupported checks null.
  const posture = await collectDevicePosture();

  return {
    deviceId: deviceId || 'DEVICE-' + Math.random().toString(36).substring(2, 9).toUpperCase(),
    deviceName,
    deviceType: 'Phone',
    os,
    osName: Device.osName ?? (Platform.OS === 'android' ? 'Android' : 'iOS'),
    osVersion: Device.osVersion ?? 'Unknown',
    manufacturer: Device.manufacturer ?? 'Unknown',
    modelName: Device.modelName ?? 'Unknown Model',
    hardwareFingerprint,
    posture,
    appVersion: Application.nativeApplicationVersion ?? '1.0.0',
    buildVersion: Application.nativeBuildVersion ?? '1',
    registeredAt: new Date().toISOString(),
  };
}

export async function getCurrentDeviceId() {
  const telemetry = await collectDeviceTelemetry();
  return telemetry.deviceId;
}

export async function collectDevicePosture() {
  if (Platform.OS === 'web') {
    return {
      screenLockEnabled: null,
      isRootedOrJailbroken: null,
      signalSource: 'unavailable-web',
    };
  }

  let isRootedOrJailbroken = null;
  try {
    if (typeof Device.isRootedExperimentalAsync === 'function') {
      const rooted = await Device.isRootedExperimentalAsync();
      isRootedOrJailbroken = typeof rooted === 'boolean' ? rooted : null;
    }
  } catch {
    isRootedOrJailbroken = null;
  }

  return {
    screenLockEnabled: null,
    isRootedOrJailbroken,
    signalSource: isRootedOrJailbroken === null ? 'unavailable-native' : 'expo-device',
  };
}

function getBrowserDeviceId() {
  const storageKey = 'safe-passage.mobile.browser-device-id';
  const existing = globalThis.localStorage.getItem(storageKey);
  if (existing) return existing;

  const deviceId = `WEB-${globalThis.crypto.randomUUID()}`;
  globalThis.localStorage.setItem(storageKey, deviceId);
  return deviceId;
}

/**
 * Builds a deterministic mock hardware fingerprint from stable device properties.
 * In production this would use a native module for true TPM/Secure Enclave data.
 */
function buildHardwareFingerprint() {
  const components = [
    Device.modelName ?? '',
    Device.manufacturer ?? '',
    Device.osName ?? '',
    Device.osVersion ?? '',
    Device.totalMemory?.toString() ?? '',
    Device.supportedCpuArchitectures?.join(',') ?? '',
  ];
  // Simple deterministic hash simulation (replace with real crypto in production)
  const raw = components.join('|');
  let hash = 0;
  for (let i = 0; i < raw.length; i++) {
    hash = (Math.imul(31, hash) + raw.charCodeAt(i)) | 0;
  }
  return `FP-${Math.abs(hash).toString(16).toUpperCase().padStart(8, '0')}`;
}

/**
 * Sends device telemetry to the backend for registration.
 * @param {object} telemetry - The collected device telemetry object.
 * @returns {Promise<{success: boolean, status: string, deviceId: string, message: string}>}
 */
export async function registerDeviceWithBackend(telemetry, credentials = null) {
  console.log('[DeviceService] Registering device with telemetry:', telemetry);

  const token = await getToken();
  const approvalDeviceId = await getApprovalDeviceId();
  if (!token && (!credentials?.username?.trim() || !credentials?.password))
    throw new Error('Sign-in is still waiting for approval. Enter your account credentials to register this device.');

  const payload = {
    deviceId: telemetry.deviceId,
    deviceName: telemetry.deviceName,
    deviceType: telemetry.deviceType || 'Phone',
    os: telemetry.os || `${telemetry.osName} ${telemetry.osVersion}`.trim(),
    signingPublicKey: await getDeviceSigningPublicKey(getUserIdFromToken(token) ?? credentials?.username?.trim()),
    posture: telemetry.posture ?? null,
  };

  const isPendingEnrollment = !token;
  const response = await fetch(`${BASE_URL}/api/devices/${isPendingEnrollment ? 'register-pending' : 'register'}`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      ...getApplicationHeaders(approvalDeviceId ?? telemetry.deviceId),
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
    body: JSON.stringify(isPendingEnrollment ? { ...payload, ...credentials } : payload),
  });

  if (!response.ok) {
    const err = await response.json().catch(() => ({}));
    throw new Error(err.detail ?? err.title ?? response.statusText ?? 'Registration failed.');
  }

  const data = await response.json().catch(() => ({}));
  return {
    success: true,
    status: data.status || 'ACTIVE',
    deviceId: data.deviceId ?? telemetry.deviceId,
    message: 'Your device is registered and ready to use.',
    submittedAt: data.registrationDate ?? new Date().toISOString(),
    raw: data,
  };
}

/**
 * Sends an MFA approval or denial decision to the backend.
 * @param {string} requestId - The MFA request ID from the push notification.
 * @param {'APPROVE' | 'DENY'} decision
 */
export async function submitMfaDecision(requestId, deviceId, decision) {
  const token = await getToken();
  const approvalDeviceId = deviceId ?? await getApprovalDeviceId();
  const headers = {
    'Content-Type': 'application/json',
    ...getApplicationHeaders(approvalDeviceId),
    ...(token ? { Authorization: `Bearer ${token}` } : {}),
  };

  const endpoint =
    decision === 'APPROVE'
      ? `${BASE_URL}/api/auth/mfa/approve`
      : `${BASE_URL}/api/auth/mfa/deny`;

  const body = decision === 'APPROVE'
    ? JSON.stringify({
      sessionToken: requestId,
      deviceId: approvalDeviceId,
      signature: await signMfaApproval(requestId, approvalDeviceId, getUserIdFromToken(token)),
    })
    : JSON.stringify({
      sessionToken: requestId,
      deviceId: approvalDeviceId,
      signature: await signMfaApproval(requestId, approvalDeviceId, getUserIdFromToken(token)),
    });

  const response = await fetch(endpoint, {
    method: 'POST',
    headers,
    body,
  });

  if (!response.ok) {
    const err = await response.json().catch(() => ({}));
    throw new Error(err.detail ?? err.title ?? response.statusText ?? 'MFA decision failed.');
  }

  return response.json();
}
