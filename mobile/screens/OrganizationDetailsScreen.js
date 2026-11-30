import React, { useCallback, useState } from 'react';
import {
  ActivityIndicator,
  Alert,
  FlatList,
  Modal,
  RefreshControl,
  StyleSheet,
  Text,
  TextInput,
  TouchableOpacity,
  View,
} from 'react-native';
import { Ionicons } from '@expo/vector-icons';
import { useFocusEffect } from '@react-navigation/native';
import { getToken } from '../services/AuthService';
import { getRoleFromToken } from '../services/DeviceSigningService';
import {
  changeOrganizationMemberRole,
  deactivateOrganization,
  getOrganization,
  getOrganizationMembers,
  inviteOrganizationMember,
  leaveOrganization,
  lookupOrganizationInvitee,
  removeOrganizationMember,
  updateOrganization,
} from '../services/OrganizationService';

const ROLES = ['Member', 'Manager', 'Owner'];
const ADMIN_ROLES = ['admin', 'administrator', 'super admin'];

function isPlatformAdmin(role) {
  return ADMIN_ROLES.includes(String(role ?? '').toLowerCase());
}

export default function OrganizationDetailsScreen({ route, navigation }) {
  const organizationId = route.params?.organizationId;
  const [organization, setOrganization] = useState(null);
  const [members, setMembers] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [isAdmin, setIsAdmin] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [inviteIdentifier, setInviteIdentifier] = useState('');
  const [selectedInvitee, setSelectedInvitee] = useState(null);
  const [inviteLookupError, setInviteLookupError] = useState('');
  const [lookingUpInvitee, setLookingUpInvitee] = useState(false);
  const [inviteRole, setInviteRole] = useState('Member');
  const [roleDrafts, setRoleDrafts] = useState({});
  const [editVisible, setEditVisible] = useState(false);
  const [draftName, setDraftName] = useState('');
  const [draftDescription, setDraftDescription] = useState('');

  const loadOrganization = useCallback(async (quiet = false) => {
    if (quiet) setRefreshing(true);
    else setLoading(true);
    setError('');
    try {
      const [details, roster, token] = await Promise.all([
        getOrganization(organizationId),
        getOrganizationMembers(organizationId),
        getToken(),
      ]);
      setOrganization(details);
      setMembers(Array.isArray(roster) ? roster : []);
      setRoleDrafts(Object.fromEntries((Array.isArray(roster) ? roster : []).map(member => [member.userId, member.role])));
      setIsAdmin(isPlatformAdmin(getRoleFromToken(token)));
    } catch (loadError) {
      setOrganization(null);
      setMembers([]);
      setError(loadError.message || 'Could not load this organization.');
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [organizationId]);

  useFocusEffect(useCallback(() => {
    loadOrganization();
  }, [loadOrganization]));

  const role = organization?.membershipRole;
  const isOwner = role === 'Owner';
  const isManager = role === 'Manager';
  const canEdit = isAdmin || isOwner;
  const canAssignRoles = isAdmin || isOwner;
  const canInvite = canAssignRoles || isManager;
  const canManage = canInvite;
  const activeOwnerCount = members.filter(member => member.role === 'Owner' && member.status === 'Active').length;
  const canLeave = organization?.membershipStatus === 'Active'
    && (role !== 'Owner' || activeOwnerCount > 1);

  const runAction = async (action, successMessage, { leaveAfter = false } = {}) => {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action();
      if (leaveAfter) {
        navigation.goBack();
        return true;
      }
      setNotice(successMessage);
      await loadOrganization(true);
      return true;
    } catch (actionError) {
      setError(actionError.message || 'The organization action failed. Try again.');
      return false;
    } finally {
      setBusy(false);
    }
  };

  const changeInviteIdentifier = (value) => {
    setInviteIdentifier(value);
    setSelectedInvitee(null);
    setInviteLookupError('');
  };

  const resolveInvitee = async () => {
    if (busy || lookingUpInvitee) return;
    if (!inviteIdentifier.trim()) {
      setInviteLookupError('Enter a username or email address.');
      return;
    }
    setLookingUpInvitee(true);
    setInviteLookupError('');
    setSelectedInvitee(null);
    try {
      setSelectedInvitee(await lookupOrganizationInvitee(organizationId, inviteIdentifier.trim()));
    } catch (lookupError) {
      setInviteLookupError(lookupError.message || 'Could not find an active account.');
    } finally {
      setLookingUpInvitee(false);
    }
  };

  const submitInvite = async () => {
    if (!selectedInvitee) {
      setInviteLookupError('Find an active account before sending the invitation.');
      return;
    }
    const succeeded = await runAction(
      () => inviteOrganizationMember(organizationId, selectedInvitee.userId, canAssignRoles ? inviteRole : 'Member'),
      'Invitation sent.',
    );
    if (succeeded) {
      setInviteIdentifier('');
      setSelectedInvitee(null);
      setInviteLookupError('');
    }
  };

  const saveRole = (member) => {
    const nextRole = roleDrafts[member.userId] ?? member.role;
    if (nextRole === member.role) return;
    runAction(() => changeOrganizationMemberRole(organizationId, member.userId, nextRole), 'Member role updated.');
  };

  const confirmRemove = (member) => {
    Alert.alert(
      member.status === 'Invited' ? 'Revoke invitation?' : 'Remove member?',
      member.status === 'Invited'
        ? `Revoke the pending invitation for ${member.fullName || member.username}?`
        : `Remove ${member.fullName || member.username} from this organization?`,
      [
        { text: 'Cancel', style: 'cancel' },
        { text: 'Continue', style: 'destructive', onPress: () => runAction(
          () => removeOrganizationMember(organizationId, member.userId),
          member.status === 'Invited' ? 'Invitation revoked.' : 'Member removed.',
        ) },
      ],
    );
  };

  const confirmLeave = () => Alert.alert(
    'Leave organization?',
    'You will lose access to this organization. You can be invited again later.',
    [
      { text: 'Cancel', style: 'cancel' },
      { text: 'Leave', style: 'destructive', onPress: () => runAction(
        () => leaveOrganization(organizationId), '', { leaveAfter: true },
      ) },
    ],
  );

  const confirmDeactivate = () => Alert.alert(
    'Deactivate organization?',
    'Members will lose access. Membership records will be retained.',
    [
      { text: 'Cancel', style: 'cancel' },
      { text: 'Deactivate', style: 'destructive', onPress: () => runAction(
        () => deactivateOrganization(organizationId), '', { leaveAfter: true },
      ) },
    ],
  );

  const openEdit = () => {
    setDraftName(organization?.name ?? '');
    setDraftDescription(organization?.description ?? '');
    setEditVisible(true);
  };

  const saveDetails = () => {
    if (!draftName.trim()) {
      setError('Organization name is required.');
      return;
    }
    runAction(async () => {
      await updateOrganization(organizationId, draftName.trim(), draftDescription.trim() || null);
      setEditVisible(false);
    }, 'Organization details saved.');
  };

  const renderMember = ({ item }) => {
    const mayRemove = isAdmin || isOwner || (isManager && item.role === 'Member');
    const showRoleControl = canAssignRoles && item.status === 'Active';
    const nextRole = roleDrafts[item.userId] ?? item.role;
    return (
      <View style={styles.memberRow}>
        <View style={styles.avatar}><Text style={styles.avatarText}>{(item.fullName || item.username || '?').slice(0, 1).toUpperCase()}</Text></View>
        <View style={styles.memberMain}>
          <Text style={styles.memberName}>{item.fullName || item.username}</Text>
          <Text style={styles.memberSub}>{item.username} · {item.status === 'Invited' ? 'Invitation pending' : item.role}</Text>
          {showRoleControl ? (
            <View style={styles.roleRow}>
              {ROLES.map(option => (
                <TouchableOpacity
                  key={option}
                  style={[styles.roleOption, nextRole === option && styles.roleSelected]}
                  onPress={() => setRoleDrafts(current => ({ ...current, [item.userId]: option }))}
                  disabled={busy}
                >
                  <Text style={[styles.roleOptionText, nextRole === option && styles.roleSelectedText]}>{option}</Text>
                </TouchableOpacity>
              ))}
              {nextRole !== item.role ? <TouchableOpacity onPress={() => saveRole(item)} disabled={busy}><Text style={styles.actionLink}>Save</Text></TouchableOpacity> : null}
            </View>
          ) : null}
        </View>
        {mayRemove ? (
          <TouchableOpacity style={styles.removeButton} onPress={() => confirmRemove(item)} disabled={busy} accessibilityLabel="Remove member">
            <Ionicons name="person-remove-outline" size={18} color="#f87171" />
          </TouchableOpacity>
        ) : null}
      </View>
    );
  };

  if (loading) {
    return <View style={styles.center}><ActivityIndicator color="#2dd4bf" size="large" /><Text style={styles.loadingText}>Loading organization…</Text></View>;
  }

  if (!organization) {
    return (
      <View style={styles.center}>
        <Ionicons name="cloud-offline-outline" size={32} color="#f87171" />
        <Text style={styles.errorText}>{error || 'This organization is unavailable.'}</Text>
        <TouchableOpacity style={styles.retryButton} onPress={() => loadOrganization()}><Text style={styles.retryText}>Try again</Text></TouchableOpacity>
      </View>
    );
  }

  return (
    <View style={styles.container}>
      <FlatList
        data={members}
        keyExtractor={item => item.userId}
        renderItem={renderMember}
        refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => loadOrganization(true)} tintColor="#2dd4bf" />}
        ListHeaderComponent={(
          <>
            <View style={styles.orgHeader}>
              <TouchableOpacity style={styles.backButton} onPress={() => navigation.goBack()} accessibilityLabel="Back to organizations">
                <Ionicons name="arrow-back" size={20} color="#cbd5e1" />
              </TouchableOpacity>
              <View style={styles.orgIcon}><Ionicons name="business" size={23} color="#2dd4bf" /></View>
              <View style={styles.orgHeadingCopy}>
                <Text style={styles.orgTitle}>{organization.name}</Text>
                <Text style={styles.orgDescription}>{organization.description || 'No description provided.'}</Text>
              </View>
              {canEdit && organization.isActive ? (
                <TouchableOpacity onPress={openEdit} accessibilityLabel="Edit organization">
                  <Ionicons name="create-outline" size={21} color="#2dd4bf" />
                </TouchableOpacity>
              ) : null}
            </View>

            {organization.isActive === false ? <Text style={styles.archived}>This organization is archived.</Text> : null}
            {notice ? <Text style={styles.notice}>{notice}</Text> : null}
            {error ? <View style={styles.errorBox}><Text style={styles.errorText}>{error}</Text></View> : null}

            <View style={styles.summaryCard}>
              <View><Text style={styles.summaryValue}>{organization.activeMemberCount}</Text><Text style={styles.summaryLabel}>Active members</Text></View>
              <View><Text style={styles.summaryValue}>{organization.membershipRole || (isAdmin ? 'Admin' : 'Member')}</Text><Text style={styles.summaryLabel}>Your role</Text></View>
              <View><Text style={styles.summaryValue}>{new Date(organization.createdAt).toLocaleDateString()}</Text><Text style={styles.summaryLabel}>Created</Text></View>
            </View>

            {canInvite && organization.isActive ? (
              <View style={styles.panel}>
                <Text style={styles.sectionTitle}>Invite member</Text>
                <Text style={styles.helper}>Find an existing active account by username or email.</Text>
                <TextInput
                  value={inviteIdentifier}
                  onChangeText={changeInviteIdentifier}
                  style={styles.input}
                  placeholder="Username or email"
                  placeholderTextColor="#64748b"
                  autoCapitalize="none"
                  autoCorrect={false}
                  maxLength={320}
                />
                <TouchableOpacity style={[styles.lookupButton, (busy || lookingUpInvitee) && styles.disabled]} onPress={resolveInvitee} disabled={busy || lookingUpInvitee}>
                  <Text style={styles.lookupText}>{lookingUpInvitee ? 'Finding account…' : 'Find active account'}</Text>
                </TouchableOpacity>
                {selectedInvitee ? <Text style={styles.helper}>Selected: {selectedInvitee.fullName || selectedInvitee.username} · {selectedInvitee.email}</Text> : null}
                {inviteLookupError ? <Text style={styles.errorText}>{inviteLookupError}</Text> : null}
                {canAssignRoles ? (
                  <View style={styles.roleRow}>
                    {ROLES.map(option => (
                      <TouchableOpacity key={option} style={[styles.roleOption, inviteRole === option && styles.roleSelected]} onPress={() => setInviteRole(option)}>
                        <Text style={[styles.roleOptionText, inviteRole === option && styles.roleSelectedText]}>{option}</Text>
                      </TouchableOpacity>
                    ))}
                  </View>
                ) : null}
                <TouchableOpacity style={[styles.primaryButton, (busy || !selectedInvitee) && styles.disabled]} onPress={submitInvite} disabled={busy || !selectedInvitee}>
                  <Text style={styles.primaryButtonText}>{busy ? 'Sending…' : 'Send invitation'}</Text>
                </TouchableOpacity>
              </View>
            ) : null}

            <View style={styles.sectionHeading}>
              <View><Text style={styles.sectionTitle}>Members</Text><Text style={styles.sectionSubtitle}>{canManage ? 'Active members and pending invitations' : 'Active members'}</Text></View>
              <Text style={styles.memberCount}>{members.length}</Text>
            </View>
            {members.length === 0 ? <Text style={styles.emptyMembers}>No members to show.</Text> : null}
          </>
        )}
        ListFooterComponent={(
          <>
            {canLeave && organization.isActive ? (
              <TouchableOpacity style={styles.leaveButton} onPress={confirmLeave} disabled={busy}>
                <Text style={styles.leaveText}>Leave organization</Text>
              </TouchableOpacity>
            ) : null}
            {canEdit && organization.isActive ? (
              <TouchableOpacity style={styles.deactivateButton} onPress={confirmDeactivate} disabled={busy}>
                <Text style={styles.deactivateText}>Deactivate organization</Text>
              </TouchableOpacity>
            ) : null}
          </>
        )}
        contentContainerStyle={styles.listContent}
      />

      <Modal visible={editVisible} transparent animationType="slide" onRequestClose={() => !busy && setEditVisible(false)}>
        <View style={styles.modalBackdrop}>
          <View style={styles.modalCard}>
            <Text style={styles.sectionTitle}>Edit organization</Text>
            <TextInput style={styles.input} value={draftName} onChangeText={setDraftName} placeholder="Organization name" placeholderTextColor="#64748b" maxLength={120} />
            <TextInput style={[styles.input, styles.multiline]} value={draftDescription} onChangeText={setDraftDescription} placeholder="Description" placeholderTextColor="#64748b" maxLength={1000} multiline />
            <TouchableOpacity style={[styles.primaryButton, busy && styles.disabled]} onPress={saveDetails} disabled={busy}>
              <Text style={styles.primaryButtonText}>{busy ? 'Saving…' : 'Save changes'}</Text>
            </TouchableOpacity>
            <TouchableOpacity style={styles.cancelButton} onPress={() => !busy && setEditVisible(false)} disabled={busy}><Text style={styles.cancelText}>Cancel</Text></TouchableOpacity>
          </View>
        </View>
      </Modal>
    </View>
  );
}

const styles = StyleSheet.create({
  container: { flex: 1, backgroundColor: '#020617' },
  center: { flex: 1, justifyContent: 'center', alignItems: 'center', backgroundColor: '#020617', padding: 24 },
  loadingText: { color: '#94a3b8', fontSize: 12, marginTop: 12 },
  listContent: { paddingHorizontal: 15, paddingTop: 13, paddingBottom: 24 },
  orgHeader: { flexDirection: 'row', alignItems: 'center', gap: 10, marginBottom: 15 },
  backButton: { width: 31, height: 38, justifyContent: 'center' },
  orgIcon: { width: 42, height: 42, borderRadius: 13, backgroundColor: '#134e4a', alignItems: 'center', justifyContent: 'center' },
  orgHeadingCopy: { flex: 1 },
  orgTitle: { color: '#f8fafc', fontSize: 17, fontWeight: '700' },
  orgDescription: { color: '#94a3b8', fontSize: 11, marginTop: 4, lineHeight: 16 },
  summaryCard: { flexDirection: 'row', justifyContent: 'space-between', backgroundColor: '#0f172a', borderColor: '#1e293b', borderWidth: 1, borderRadius: 12, padding: 13, marginBottom: 13 },
  summaryValue: { color: '#f8fafc', fontSize: 13, fontWeight: '700' },
  summaryLabel: { color: '#64748b', fontSize: 9, marginTop: 4 },
  panel: { backgroundColor: '#0f172a', borderColor: '#1e293b', borderWidth: 1, borderRadius: 12, padding: 14, marginBottom: 14 },
  sectionTitle: { color: '#f8fafc', fontSize: 14, fontWeight: '700' },
  sectionSubtitle: { color: '#64748b', fontSize: 10, marginTop: 4 },
  helper: { color: '#64748b', fontSize: 10, lineHeight: 15, marginTop: 5, marginBottom: 9 },
  lookupButton: { alignSelf: 'flex-start', paddingVertical: 7, paddingHorizontal: 10, marginTop: -3, marginBottom: 7, borderWidth: 1, borderColor: '#0f766e', borderRadius: 7 },
  lookupText: { color: '#5eead4', fontSize: 10, fontWeight: '600' },
  input: { backgroundColor: '#020617', borderWidth: 1, borderColor: '#334155', borderRadius: 8, paddingHorizontal: 10, paddingVertical: 9, color: '#f8fafc', fontSize: 12, marginBottom: 9 },
  multiline: { minHeight: 70, textAlignVertical: 'top' },
  primaryButton: { alignItems: 'center', backgroundColor: '#0f766e', borderRadius: 8, paddingVertical: 10, marginTop: 5 },
  primaryButtonText: { color: '#f0fdfa', fontSize: 12, fontWeight: '700' },
  disabled: { opacity: 0.55 },
  roleRow: { flexDirection: 'row', flexWrap: 'wrap', alignItems: 'center', gap: 6, marginVertical: 7 },
  roleOption: { borderWidth: 1, borderColor: '#334155', borderRadius: 99, paddingHorizontal: 9, paddingVertical: 5 },
  roleSelected: { backgroundColor: '#134e4a', borderColor: '#0f766e' },
  roleOptionText: { color: '#94a3b8', fontSize: 9, fontWeight: '600' },
  roleSelectedText: { color: '#5eead4' },
  actionLink: { color: '#2dd4bf', fontSize: 11, fontWeight: '700', paddingHorizontal: 5 },
  sectionHeading: { flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center', marginBottom: 9 },
  memberCount: { color: '#94a3b8', fontSize: 11 },
  memberRow: { flexDirection: 'row', alignItems: 'flex-start', backgroundColor: '#0f172a', borderColor: '#1e293b', borderWidth: 1, borderRadius: 11, padding: 11, marginBottom: 8 },
  avatar: { width: 34, height: 34, borderRadius: 17, backgroundColor: '#1e293b', alignItems: 'center', justifyContent: 'center', marginRight: 10 },
  avatarText: { color: '#cbd5e1', fontSize: 13, fontWeight: '700' },
  memberMain: { flex: 1 },
  memberName: { color: '#f1f5f9', fontSize: 12, fontWeight: '600' },
  memberSub: { color: '#64748b', fontSize: 10, marginTop: 3 },
  removeButton: { padding: 5, marginLeft: 3 },
  emptyMembers: { color: '#64748b', textAlign: 'center', paddingVertical: 20, fontSize: 12 },
  errorBox: { backgroundColor: '#3f1d24', borderWidth: 1, borderColor: '#7f1d1d', borderRadius: 8, padding: 10, marginBottom: 11 },
  errorText: { color: '#fca5a5', fontSize: 11, lineHeight: 16 },
  notice: { color: '#5eead4', fontSize: 11, marginBottom: 10 },
  retryButton: { marginTop: 10, padding: 9, backgroundColor: '#0f766e', borderRadius: 7 },
  retryText: { color: '#f0fdfa', fontSize: 12, fontWeight: '700' },
  archived: { color: '#fbbf24', fontSize: 11, marginBottom: 10 },
  leaveButton: { alignItems: 'center', padding: 12, borderWidth: 1, borderColor: '#475569', borderRadius: 8, marginTop: 13 },
  leaveText: { color: '#cbd5e1', fontSize: 11, fontWeight: '600' },
  deactivateButton: { alignItems: 'center', padding: 12, borderWidth: 1, borderColor: '#7f1d1d', borderRadius: 8, marginTop: 8 },
  deactivateText: { color: '#f87171', fontSize: 11, fontWeight: '600' },
  modalBackdrop: { flex: 1, justifyContent: 'center', padding: 18, backgroundColor: '#0009' },
  modalCard: { backgroundColor: '#0f172a', borderColor: '#334155', borderWidth: 1, borderRadius: 14, padding: 17 },
  cancelButton: { alignItems: 'center', padding: 11 },
  cancelText: { color: '#94a3b8', fontSize: 12 },
});
