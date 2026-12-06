import React, { useState } from 'react';
import { ActivityIndicator, KeyboardAvoidingView, Platform, StyleSheet, Text, TextInput, TouchableOpacity, View } from 'react-native';
import { collectDeviceTelemetry } from '../services/DeviceService';
import { saveAccessToken } from '../services/AuthService';
import { bindSigningKeyToAccount, getDeviceSigningPublicKey, getUserIdFromToken, storeApprovalDeviceId } from '../services/DeviceSigningService';
import { startMfaRealtime } from '../services/RealtimeService';
import { BASE_URL, getApplicationHeaders } from '../config';

export default function DeviceEnrollmentScreen({ navigation }) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [setupResult, setSetupResult] = useState(null);
  const [recoveryEmail, setRecoveryEmail] = useState('');
  const [recoveryCode, setRecoveryCode] = useState('');
  const [recoveryDeviceId, setRecoveryDeviceId] = useState('');

  const enroll = async () => {
    if (!username.trim() || !password) { setError('Enter your username and password.'); return; }
    setBusy(true);
    setError('');
    try {
      const telemetry = await collectDeviceTelemetry();
      const response = await fetch(`${BASE_URL}/api/devices/bootstrap`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', ...getApplicationHeaders(telemetry.deviceId) },
        body: JSON.stringify({
          username: username.trim(), password,
          deviceId: telemetry.deviceId, deviceName: telemetry.deviceName,
          deviceType: telemetry.deviceType, os: telemetry.os,
          signingPublicKey: await getDeviceSigningPublicKey(username.trim()),
        }),
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok && response.status === 409 && data.title === 'Device setup unavailable') {
        const signingPublicKey = await getDeviceSigningPublicKey(username.trim());
        const payload = {
          username: username.trim(), password,
          deviceId: telemetry.deviceId, deviceName: telemetry.deviceName,
          deviceType: telemetry.deviceType, os: telemetry.os,
          signingPublicKey,
          posture: telemetry.posture ?? null,
        };
        const pendingResponse = await fetch(`${BASE_URL}/api/devices/register-pending`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', ...getApplicationHeaders(telemetry.deviceId) },
          body: JSON.stringify(payload),
        });
        if (pendingResponse.ok) {
          setSetupResult('registered');
          setPassword('');
          return;
        }

        const pendingData = await pendingResponse.json().catch(() => ({}));
        if (pendingResponse.status !== 409) {
          throw new Error(pendingData.detail ?? pendingData.title ?? 'Could not register this phone for approval.');
        }

        const recoveryResponse = await fetch(`${BASE_URL}/api/devices/recover-signing-key`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', ...getApplicationHeaders(telemetry.deviceId) },
          body: JSON.stringify(payload),
        });
        const recoveryData = await recoveryResponse.json().catch(() => ({}));
        if (!recoveryResponse.ok) throw new Error(recoveryData.detail ?? recoveryData.title ?? 'Could not submit the device recovery request.');
        setRecoveryEmail(recoveryData.maskedEmail ?? 'your account email');
        setRecoveryDeviceId(telemetry.deviceId);
        setSetupResult('recovery-email');
        setPassword('');
        return;
      }
      if (!response.ok) throw new Error(data.detail ?? data.title ?? 'Phone setup failed.');
      const accountId = getUserIdFromToken(data.accessToken);
      if (accountId) await bindSigningKeyToAccount(username.trim(), accountId);
      await saveAccessToken(data.accessToken);
      await storeApprovalDeviceId(data.deviceId);
      await startMfaRealtime();
      navigation.replace('Main');
    } catch (exception) {
      setError(exception.message ?? 'Phone setup failed. Check that the backend is running.');
    } finally { setBusy(false); }
  };

  const confirmRecovery = async () => {
    if (!/^\d{6}$/.test(recoveryCode)) { setError('Enter the 6-digit code sent to your email.'); return; }
    setBusy(true);
    setError('');
    try {
      const response = await fetch(`${BASE_URL}/api/devices/recover-signing-key/confirm`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', ...getApplicationHeaders(recoveryDeviceId) },
        body: JSON.stringify({ username: username.trim(), deviceId: recoveryDeviceId, code: recoveryCode }),
      });
      const data = await response.json().catch(() => ({}));
      if (!response.ok) throw new Error(data.detail ?? data.title ?? 'Could not verify the email code.');
      setSetupResult('recovery-complete');
      setRecoveryCode('');
    } catch (exception) {
      setError(exception.message ?? 'Could not verify the email code.');
    } finally { setBusy(false); }
  };

  return (
    <KeyboardAvoidingView style={styles.container} behavior={Platform.OS === 'ios' ? 'padding' : 'height'}>
      <View style={styles.card}>
        {setupResult ? <Text style={styles.title}>{setupResult === 'registered' ? 'Device registered' : setupResult === 'recovery-email' ? 'Verify your email' : 'Device setup complete'}</Text> : <Text style={styles.title}>Set up this phone</Text>}
        {setupResult ? (
          <>
            <Text style={styles.description}>
              {setupResult === 'registered'
                ? 'This phone is now trusted. Return to sign in to complete login. A security alert was added to your web Notifications and mobile Activity. If this was not you, disable the device in My Devices and change your password.'
                : setupResult === 'recovery-email'
                  ? `Enter the 6-digit verification code we sent to ${recoveryEmail}. This code expires in 10 minutes.`
                  : 'Your mobile approval setup is complete. Return to sign in to continue.'}
            </Text>
            {setupResult === 'recovery-email' ? (
              <>
                <Text style={styles.label}>Email verification code</Text>
                <TextInput style={styles.input} value={recoveryCode} onChangeText={value => setRecoveryCode(value.replace(/\D/g, '').slice(0, 6))} keyboardType="number-pad" autoComplete="one-time-code" maxLength={6} editable={!busy} />
                {error ? <Text accessibilityRole="alert" style={styles.error}>{error}</Text> : null}
                <TouchableOpacity style={[styles.button, busy && styles.disabled]} onPress={confirmRecovery} disabled={busy}>
                  {busy ? <ActivityIndicator color="#fff" /> : <Text style={styles.buttonText}>Verify code</Text>}
                </TouchableOpacity>
              </>
            ) : (
              <TouchableOpacity style={styles.button} onPress={() => navigation.replace('Login')}>
                <Text style={styles.buttonText}>Back to sign in</Text>
              </TouchableOpacity>
            )}
          </>
        ) : <>
        <Text style={styles.description}>Sign in with your Safe Passage account to link this phone for MFA approvals. A new phone is trusted after your credentials and device security checks pass. Replacing a phone with an unrecognized signing key requires a one-time code sent to your verified account email.</Text>
        <Text style={styles.label}>Email or username</Text>
        <TextInput style={styles.input} autoCapitalize="none" autoCorrect={false} value={username} onChangeText={setUsername} editable={!busy} />
        <Text style={styles.label}>Password</Text>
        <TextInput style={styles.input} secureTextEntry value={password} onChangeText={setPassword} editable={!busy} />
        {error ? <Text accessibilityRole="alert" style={styles.error}>{error}</Text> : null}
        <TouchableOpacity style={[styles.button, busy && styles.disabled]} onPress={enroll} disabled={busy}>
          {busy ? <ActivityIndicator color="#fff" /> : <Text style={styles.buttonText}>Continue</Text>}
        </TouchableOpacity>
        </>}
      </View>
    </KeyboardAvoidingView>
  );
}

const styles = StyleSheet.create({
  container: { flex: 1, justifyContent: 'center', backgroundColor: '#020617', padding: 24 },
  card: { backgroundColor: '#0f172a', padding: 22, borderRadius: 12 },
  title: { color: '#f8fafc', fontSize: 22, fontWeight: '700', marginBottom: 10 },
  description: { color: '#94a3b8', lineHeight: 21, marginBottom: 20 },
  label: { color: '#cbd5e1', marginBottom: 7, marginTop: 12 },
  input: { backgroundColor: '#020617', borderWidth: 1, borderColor: '#334155', borderRadius: 7, padding: 13, color: '#f8fafc' },
  error: { color: '#f87171', marginTop: 14 },
  button: { backgroundColor: '#0284c7', padding: 15, borderRadius: 7, alignItems: 'center', marginTop: 22 },
  disabled: { opacity: 0.6 },
  buttonText: { color: '#fff', fontWeight: '700' },
});
