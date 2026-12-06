function send(msg) {
  return new Promise((resolve) => chrome.runtime.sendMessage(msg, resolve));
}

async function getActiveTab() {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab;
}

chrome.tabs.onActivated.addListener(() => refresh());
chrome.tabs.onUpdated.addListener((_tabId, changeInfo, tab) => {
  if (tab.active && (changeInfo.status === 'complete' || changeInfo.url)) refresh();
});
chrome.windows.onFocusChanged.addListener(() => refresh());
chrome.runtime.onMessage.addListener((message) => {
  if (message.type === 'LOGIN_APPROVAL_PENDING') {
    document.getElementById('loginPendingTitle').textContent = 'Waiting for mobile approval';
    document.getElementById('loginPendingMessage').textContent = 'Approve this Safe Passage sign-in on your trusted mobile device. This panel will continue automatically.';
  }
  if (message.type === 'SITE_GATE_STATUS_UPDATE') {
    getActiveTab().then((tab) => {
      if (tab?.id !== message.tabId) return;
      const status = document.getElementById('statusMsg');
      if (status) status.textContent = message.status;
    });
  }
});

async function refresh() {
  const statusMsg = document.getElementById('statusMsg');
  const loginView = document.getElementById('loginView');
  const signedInView = document.getElementById('signedInView');
  const upgradePrompt = document.getElementById('upgradePrompt');

  const res = await send({ type: 'GET_STATE' });
  if (!res?.ok) {
    statusMsg.textContent = res?.error || 'Error loading state';
    return;
  }

  document.getElementById('apiUrl').value = res.apiUrl;

  if (!res.signedIn) {
    statusMsg.textContent = res.proRequired
      ? 'Browser-extension website protection requires Safe Passage Pro.'
      : 'Not signed in.';
    upgradePrompt.classList.toggle('hidden', !res.proRequired);
    loginView.classList.remove('hidden');
    signedInView.classList.add('hidden');
    return;
  }

  upgradePrompt.classList.add('hidden');
  statusMsg.textContent = `Connected to ${res.apiUrl}`;
  loginView.classList.add('hidden');
  signedInView.classList.remove('hidden');
  document.getElementById('userLabel').textContent = res.username || 'Signed in';

  const tab = await getActiveTab();
  if (tab?.url && tab.url.startsWith('http')) {
    const parsed = new URL(tab.url);
    document.getElementById('siteOrigin').value = parsed.origin;
    if (!document.getElementById('siteName').value) {
      document.getElementById('siteName').value = parsed.hostname;
    }
  }

  const list = document.getElementById('sitesList');
  if (!res.customSites.length) {
    list.innerHTML = '<div class="status">No custom sites saved yet.</div>';
  } else {
    list.innerHTML = '';
    for (const s of res.customSites) {
      const row = document.createElement('div');
      row.className = 'site-row';
      const info = document.createElement('div');
      info.className = 'site-info';
      const name = document.createElement('strong');
      name.textContent = s.name;
      const details = document.createElement('span');
      details.style.cssText = 'display:block;color:#939aa3;font-size:11px;';
      details.textContent = [s.url || s.origin, s.category, s.verificationStatus, s.lockedByPlan ? 'Pro required' : '', s.hasTotpSecret ? '2FA saved' : ''].filter(Boolean).join(' · ');
      info.append(name, details);
      const del = document.createElement('button');
      del.className = 'danger';
      del.textContent = 'Remove';
      del.addEventListener('click', async () => {
        if (!window.confirm(`Remove ${s.name} from your vault? This also deletes its saved credentials and 2FA secret.`)) return;
        del.disabled = true;
        const result = await send({ type: 'DELETE_CUSTOM_SITE', id: s.id });
        if (!result?.ok) {
          document.getElementById('statusMsg').textContent = result?.error || 'Could not remove the saved site.';
          del.disabled = false;
          return;
        }
        await refresh();
      });
      row.append(info, del);
      list.appendChild(row);
    }
  }
}

async function signInToExtension() {
  const btn = document.getElementById('loginBtn');
  const statusMsg = document.getElementById('statusMsg');
  const loginView = document.getElementById('loginView');
  const loginPending = document.getElementById('loginPending');
  const pendingTitle = document.getElementById('loginPendingTitle');
  const pendingMessage = document.getElementById('loginPendingMessage');
  const username = document.getElementById('loginUser').value.trim();
  const password = document.getElementById('loginPass').value;
  if (!username || !password) {
    statusMsg.textContent = 'Enter your Safe Passage username and password.';
    return;
  }
  btn.disabled = true;
  loginView.classList.add('hidden');
  loginPending.classList.remove('hidden');
  pendingTitle.textContent = 'Signing in to Safe Passage';
  pendingMessage.textContent = 'Sending your sign-in request. Keep this panel open.';
  statusMsg.textContent = 'Signing in...';

  const res = await send({
    type: 'LOGIN',
    apiUrl: document.getElementById('apiUrl').value.trim(),
    username,
    password,
  });

  btn.disabled = false;
  if (!res?.ok) {
    loginPending.classList.add('hidden');
    loginView.classList.remove('hidden');
    statusMsg.textContent = res?.error || 'Login failed';
    document.getElementById('upgradePrompt').classList.toggle('hidden', !res?.proRequired);
    return;
  }
  loginPending.classList.add('hidden');
  document.getElementById('loginPass').value = '';
  await refresh();
  const tab = await getActiveTab();
  if (tab?.id && tab.url?.startsWith('http')) {
    chrome.tabs.sendMessage(tab.id, { type: 'SITE_ACCESS_RETRY', signedIn: true }, () => void chrome.runtime.lastError);
  }
}

document.getElementById('loginBtn').addEventListener('click', signInToExtension);

document.getElementById('logoutBtn').addEventListener('click', async () => {
  const result = await send({ type: 'LOGOUT' });
  if (!result?.ok) {
    document.getElementById('statusMsg').textContent = result?.error || 'Could not sign out.';
    return;
  }
  await refresh();
  document.getElementById('statusMsg').textContent = 'Signed out. Website sign-in pages are no longer gated.';
});

document.getElementById('saveSiteBtn').addEventListener('click', async () => {
  const statusMsg = document.getElementById('statusMsg');
  const name = document.getElementById('siteName').value.trim();
  const url = document.getElementById('siteOrigin').value.trim();
  if (!name || !url) {
    statusMsg.textContent = 'Enter a label and login/web URL for this site.';
    return;
  }
  const res = await send({
    type: 'SAVE_CUSTOM_SITE',
    name,
    url,
    category: document.getElementById('siteCategory').value,
    description: document.getElementById('siteDescription').value.trim(),
    siteUsername: document.getElementById('siteUser').value.trim(),
    sitePassword: document.getElementById('sitePass').value,
    totpSecret: document.getElementById('siteTotpSecret').value,
  });
  document.getElementById('sitePass').value = '';
  document.getElementById('siteTotpSecret').value = '';
  if (res?.ok) {
    const tab = await getActiveTab();
    if (tab?.id && tab.url?.startsWith('http') && new URL(tab.url).origin === res.origin) {
      chrome.tabs.sendMessage(tab.id, { type: 'START_SITE_GATE', signedIn: true, siteName: document.getElementById('siteName').value.trim() }, () => void chrome.runtime.lastError);
    }
  }
  await refresh();
  statusMsg.textContent = res?.ok
    ? `Saved ${name}. It is synced with My Applications and is ready for mobile-approved sign-in.`
    : (res?.error || 'Failed to save site');
});

refresh();

document.getElementById('togglePassword').addEventListener('click', () => {
  const input = document.getElementById('sitePass');
  const button = document.getElementById('togglePassword');
  const reveal = input.type === 'password';
  input.type = reveal ? 'text' : 'password';
  button.textContent = reveal ? 'Hide' : 'Show';
  button.setAttribute('aria-label', reveal ? 'Hide password' : 'Show password');
});
