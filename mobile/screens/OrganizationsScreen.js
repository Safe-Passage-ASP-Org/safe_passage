import React, { useCallback, useState } from 'react';
import {
  ActivityIndicator,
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
import { useFocusEffect, useNavigation } from '@react-navigation/native';
import { getToken } from '../services/AuthService';
import { getRoleFromToken } from '../services/DeviceSigningService';
import { createOrganization, getOrganizations, lookupOrganizationUser, respondToOrganizationInvitation } from '../services/OrganizationService';

const ADMIN_ROLES = ['admin', 'administrator', 'super admin'];

function isPlatformAdmin(role) {
  return ADMIN_ROLES.includes(String(role ?? '').toLowerCase());
}

function OrganizationCard({ item, busy, onOpen, onInvitation }) {
  const invited = item.membershipStatus === 'Invited';
  return (
    <View style={styles.card}>
      <TouchableOpacity activeOpacity={invited ? 1 : 0.78} onPress={() => !invited && onOpen(item)} disabled={invited}>
        <View style={styles.cardHeading}>
          <View style={styles.cardIcon}><Ionicons name="business-outline" size={20} color="#2dd4bf" /></View>
          <View style={styles.cardCopy}>
            <Text style={styles.orgName}>{item.name}</Text>
            <Text style={styles.orgDescription} numberOfLines={2}>{item.description || 'No description provided.'}</Text>
          </View>
          <View style={[styles.badge, invited && styles.pendingBadge]}>
            <Text style={[styles.badgeText, invited && styles.pendingBadgeText]}>{invited ? 'INVITED' : item.membershipRole || 'ADMIN'}</Text>
          </View>
        </View>
        <Text style={styles.cardMeta}>
          {invited
            ? `Invitation received ${new Date(item.createdAt).toLocaleDateString()}`
            : `${item.activeMemberCount} active member${item.activeMemberCount === 1 ? '' : 's'} · Created ${new Date(item.createdAt).toLocaleDateString()}`}
        </Text>
      </TouchableOpacity>
      {invited ? (
        <View style={styles.invitationActions}>
          <TouchableOpacity style={styles.acceptButton} onPress={() => onInvitation(item, true)} disabled={busy}>
            <Text style={styles.acceptText}>{busy ? 'Working…' : 'Accept'}</Text>
          </TouchableOpacity>
          <TouchableOpacity style={styles.declineButton} onPress={() => onInvitation(item, false)} disabled={busy}>
            <Text style={styles.declineText}>Decline</Text>
          </TouchableOpacity>
        </View>
      ) : (
        <TouchableOpacity style={styles.openAction} onPress={() => onOpen(item)}>
          <Text style={styles.openText}>View organization</Text>
          <Ionicons name="chevron-forward" size={17} color="#2dd4bf" />
        </TouchableOpacity>
      )}
    </View>
  );
}

export default function OrganizationsScreen() {
  const navigation = useNavigation();
  const [organizations, setOrganizations] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [busyId, setBusyId] = useState('');
  const [isAdmin, setIsAdmin] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [createVisible, setCreateVisible] = useState(false);
  const [saving, setSaving] = useState(false);
  const [lookingUpOwner, setLookingUpOwner] = useState(false);
  const [draftName, setDraftName] = useState('');
  const [draftDescription, setDraftDescription] = useState('');
  const [ownerIdentifier, setOwnerIdentifier] = useState('');
  const [selectedOwner, setSelectedOwner] = useState(null);
  const [ownerLookupError, setOwnerLookupError] = useState('');
  const [formError, setFormError] = useState('');

  const loadOrganizations = useCallback(async (quiet = false) => {
    if (quiet) setRefreshing(true);
    else setLoading(true);
    setError('');
    try {
      const [items, token] = await Promise.all([getOrganizations(), getToken()]);
      setOrganizations(Array.isArray(items) ? items : []);
      setIsAdmin(isPlatformAdmin(getRoleFromToken(token)));
    } catch (loadError) {
      setOrganizations([]);
      setError(loadError.message || 'Could not load organizations. Try again.');
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, []);

  useFocusEffect(useCallback(() => {
    loadOrganizations();
  }, [loadOrganizations]));

  const openOrganization = (organization) => {
    navigation.getParent()?.navigate('OrganizationDetails', { organizationId: organization.id });
  };

  const respondToInvitation = async (organization, accept) => {
    if (busyId) return;
    setBusyId(organization.id);
    setError('');
    setNotice('');
    try {
      await respondToOrganizationInvitation(organization.id, accept);
      setNotice(accept ? `You joined ${organization.name}.` : `Invitation to ${organization.name} declined.`);
      await loadOrganizations(true);
    } catch (actionError) {
      setError(actionError.message || 'Could not update the invitation. Try again.');
    } finally {
      setBusyId('');
    }
  };

  const openCreate = () => {
    setDraftName('');
    setDraftDescription('');
    setOwnerIdentifier('');
    setSelectedOwner(null);
    setOwnerLookupError('');
    setFormError('');
    setCreateVisible(true);
  };

  const changeOwnerIdentifier = (value) => {
    setOwnerIdentifier(value);
    setSelectedOwner(null);
    setOwnerLookupError('');
  };

  const resolveOwner = async () => {
    if (lookingUpOwner || saving) return;
    if (!ownerIdentifier.trim()) {
      setOwnerLookupError('Enter a username or email address.');
      return;
    }
    setLookingUpOwner(true);
    setOwnerLookupError('');
    setSelectedOwner(null);
    try {
      setSelectedOwner(await lookupOrganizationUser(ownerIdentifier.trim()));
    } catch (lookupError) {
      setOwnerLookupError(lookupError.message || 'Could not find an active account.');
    } finally {
      setLookingUpOwner(false);
    }
  };

  const saveOrganization = async () => {
    if (saving) return;
    if (!draftName.trim()) {
      setFormError('Organization name is required.');
      return;
    }
    if (!selectedOwner) {
      setFormError('Find an active account to receive initial ownership.');
      return;
    }
    setSaving(true);
    setFormError('');
    try {
      await createOrganization(draftName.trim(), draftDescription.trim() || null, selectedOwner.userId);
      setCreateVisible(false);
      setNotice('Organization created.');
      await loadOrganizations(true);
    } catch (saveError) {
      setFormError(saveError.message || 'Could not create the organization. Check the details and try again.');
    } finally {
      setSaving(false);
    }
  };

  const renderOrganization = ({ item }) => (
    <OrganizationCard
      item={item}
      busy={busyId === item.id}
      onOpen={openOrganization}
      onInvitation={respondToInvitation}
    />
  );

  return (
    <View style={styles.container}>
      <View style={styles.header}>
        <View style={styles.headerIcon}><Ionicons name="business" size={21} color="#2dd4bf" /></View>
        <View style={styles.headerCopy}>
          <Text style={styles.title}>Organizations</Text>
          <Text style={styles.subtitle}>Teams and invitations for your account</Text>
        </View>
        {isAdmin ? (
          <TouchableOpacity style={styles.addButton} onPress={openCreate} accessibilityLabel="Create organization">
            <Ionicons name="add" size={22} color="#020617" />
          </TouchableOpacity>
        ) : null}
      </View>

      {notice ? <Text style={styles.notice}>{notice}</Text> : null}
      {error ? (
        <View style={styles.errorBox}>
          <Text style={styles.errorText}>{error}</Text>
          <TouchableOpacity onPress={() => loadOrganizations()}><Text style={styles.retry}>Retry</Text></TouchableOpacity>
        </View>
      ) : null}

      {loading ? (
        <ActivityIndicator color="#2dd4bf" size="large" style={styles.loading} />
      ) : organizations.length === 0 ? (
        <View style={styles.emptyState}>
          <Ionicons name="business-outline" size={34} color="#475569" />
          <Text style={styles.emptyTitle}>No organizations yet</Text>
          <Text style={styles.emptyCopy}>Organizations you belong to or are invited to will appear here.</Text>
        </View>
      ) : (
        <FlatList
          data={organizations}
          keyExtractor={(item) => item.id}
          renderItem={renderOrganization}
          contentContainerStyle={styles.list}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={() => loadOrganizations(true)} tintColor="#2dd4bf" />}
        />
      )}

      <Modal visible={createVisible} transparent animationType="slide" onRequestClose={() => !saving && setCreateVisible(false)}>
        <View style={styles.modalBackdrop}>
          <View style={styles.modalCard}>
            <View style={styles.modalHeading}>
              <View><Text style={styles.modalKicker}>ADMINISTRATION</Text><Text style={styles.modalTitle}>Create organization</Text></View>
              <TouchableOpacity onPress={() => !saving && setCreateVisible(false)} accessibilityLabel="Close">
                <Ionicons name="close" size={24} color="#94a3b8" />
              </TouchableOpacity>
            </View>
            <TextInput style={styles.input} value={draftName} onChangeText={setDraftName} placeholder="Organization name" placeholderTextColor="#64748b" maxLength={120} />
            <TextInput style={[styles.input, styles.multiline]} value={draftDescription} onChangeText={setDraftDescription} placeholder="Description (optional)" placeholderTextColor="#64748b" maxLength={1000} multiline />
            <TextInput style={styles.input} value={ownerIdentifier} onChangeText={changeOwnerIdentifier} placeholder="Initial owner's username or email" placeholderTextColor="#64748b" autoCapitalize="none" autoCorrect={false} maxLength={320} />
            <TouchableOpacity style={[styles.lookupButton, lookingUpOwner && styles.disabled]} onPress={resolveOwner} disabled={lookingUpOwner || saving}>
              <Text style={styles.lookupText}>{lookingUpOwner ? 'Finding account…' : 'Find active account'}</Text>
            </TouchableOpacity>
            {selectedOwner ? <Text style={styles.helper}>Owner: {selectedOwner.fullName || selectedOwner.username} · {selectedOwner.email}</Text> : null}
            {ownerLookupError ? <Text style={styles.errorText}>{ownerLookupError}</Text> : null}
            <Text style={styles.helper}>The initial owner must be an active Safe Passage account.</Text>
            {formError ? <Text style={styles.errorText}>{formError}</Text> : null}
            <TouchableOpacity style={[styles.primaryButton, (saving || !selectedOwner) && styles.disabled]} onPress={saveOrganization} disabled={saving || !selectedOwner}>
              <Text style={styles.primaryButtonText}>{saving ? 'Creating…' : 'Create organization'}</Text>
            </TouchableOpacity>
            <TouchableOpacity style={styles.cancelButton} onPress={() => !saving && setCreateVisible(false)} disabled={saving}>
              <Text style={styles.cancelText}>Cancel</Text>
            </TouchableOpacity>
          </View>
        </View>
      </Modal>
    </View>
  );
}

const styles = StyleSheet.create({
  container: { flex: 1, backgroundColor: '#020617', paddingHorizontal: 16, paddingTop: 16 },
  header: { flexDirection: 'row', alignItems: 'center', marginBottom: 15 },
  headerIcon: { width: 42, height: 42, borderRadius: 13, backgroundColor: '#134e4a', alignItems: 'center', justifyContent: 'center', marginRight: 11 },
  headerCopy: { flex: 1 },
  title: { color: '#f8fafc', fontSize: 20, fontWeight: '700' },
  subtitle: { color: '#94a3b8', fontSize: 11, marginTop: 3 },
  addButton: { width: 38, height: 38, borderRadius: 12, backgroundColor: '#2dd4bf', alignItems: 'center', justifyContent: 'center' },
  list: { gap: 11, paddingBottom: 22 },
  card: { backgroundColor: '#0f172a', borderColor: '#1e293b', borderWidth: 1, borderRadius: 13, padding: 14 },
  cardHeading: { flexDirection: 'row', alignItems: 'center', gap: 10 },
  cardIcon: { width: 38, height: 38, borderRadius: 12, backgroundColor: '#134e4a', alignItems: 'center', justifyContent: 'center' },
  cardCopy: { flex: 1 },
  orgName: { color: '#f8fafc', fontSize: 15, fontWeight: '600' },
  orgDescription: { color: '#94a3b8', fontSize: 11, marginTop: 4, lineHeight: 16 },
  badge: { backgroundColor: '#134e4a', borderRadius: 99, paddingVertical: 5, paddingHorizontal: 8 },
  badgeText: { color: '#5eead4', fontSize: 9, fontWeight: '800' },
  pendingBadge: { backgroundColor: '#78350f' },
  pendingBadgeText: { color: '#fcd34d' },
  cardMeta: { color: '#64748b', fontSize: 10, marginTop: 12 },
  openAction: { marginTop: 12, borderTopWidth: 1, borderTopColor: '#1e293b', paddingTop: 11, flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center' },
  openText: { color: '#2dd4bf', fontSize: 12, fontWeight: '600' },
  invitationActions: { flexDirection: 'row', gap: 9, marginTop: 13 },
  acceptButton: { flex: 1, backgroundColor: '#0f766e', paddingVertical: 10, borderRadius: 8, alignItems: 'center' },
  acceptText: { color: '#f0fdfa', fontSize: 12, fontWeight: '700' },
  declineButton: { paddingVertical: 10, paddingHorizontal: 15, borderWidth: 1, borderColor: '#334155', borderRadius: 8 },
  declineText: { color: '#cbd5e1', fontSize: 12, fontWeight: '600' },
  loading: { marginTop: 50 },
  emptyState: { flex: 1, alignItems: 'center', justifyContent: 'center', paddingHorizontal: 24, paddingBottom: 50 },
  emptyTitle: { color: '#e2e8f0', fontSize: 15, fontWeight: '600', marginTop: 12 },
  emptyCopy: { color: '#64748b', fontSize: 12, textAlign: 'center', lineHeight: 18, marginTop: 6 },
  errorBox: { backgroundColor: '#3f1d24', borderWidth: 1, borderColor: '#7f1d1d', borderRadius: 9, padding: 12, marginBottom: 12 },
  errorText: { color: '#fca5a5', fontSize: 12, lineHeight: 18 },
  retry: { color: '#fecaca', fontSize: 12, fontWeight: '700', marginTop: 8 },
  notice: { color: '#5eead4', fontSize: 12, marginBottom: 10 },
  modalBackdrop: { flex: 1, justifyContent: 'center', padding: 18, backgroundColor: '#0009' },
  modalCard: { backgroundColor: '#0f172a', borderWidth: 1, borderColor: '#334155', borderRadius: 16, padding: 19 },
  modalHeading: { flexDirection: 'row', justifyContent: 'space-between', marginBottom: 16 },
  modalKicker: { color: '#2dd4bf', fontSize: 9, letterSpacing: 1, fontWeight: '800' },
  modalTitle: { color: '#f8fafc', fontSize: 18, fontWeight: '700', marginTop: 5 },
  input: { color: '#f8fafc', backgroundColor: '#020617', borderColor: '#334155', borderWidth: 1, borderRadius: 8, paddingHorizontal: 11, paddingVertical: 10, fontSize: 13, marginBottom: 10 },
  multiline: { minHeight: 76, textAlignVertical: 'top' },
  helper: { color: '#64748b', fontSize: 10, marginBottom: 10, lineHeight: 15 },
  lookupButton: { alignSelf: 'flex-start', paddingVertical: 7, paddingHorizontal: 10, marginTop: -3, marginBottom: 8, borderWidth: 1, borderColor: '#0f766e', borderRadius: 7 },
  lookupText: { color: '#5eead4', fontSize: 11, fontWeight: '600' },
  primaryButton: { backgroundColor: '#2dd4bf', borderRadius: 8, alignItems: 'center', paddingVertical: 11, marginTop: 4 },
  primaryButtonText: { color: '#042f2e', fontSize: 12, fontWeight: '800' },
  cancelButton: { alignItems: 'center', padding: 10, marginTop: 4 },
  cancelText: { color: '#94a3b8', fontSize: 12 },
  disabled: { opacity: 0.55 },
});
