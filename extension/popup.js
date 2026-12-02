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
  if (message.type === 'SITE_GATE_STATUS_UPDATE') {
    getActiveTab().then((tab) => {
      if (tab?.id !== message.tabId) return;
      const label = document.getElementById('currentSiteLabel');
      if (label && message.siteName) label.textContent = message.siteName;
      const status = document.getElementById('statusMsg');
      if (status) status.textContent = message.status;
    });
  }
});

async function refresh() {
  const statusMsg = document.getElementById('statusMsg');
  const loginView = document.getElementById('loginView');
  const signedInView = document.getElementById('signedInView');

  const res = await send({ type: 'GET_STATE' });
  if (!res?.ok) {
    statusMsg.textContent = res?.error || 'Error loading state';
    return;
  }

  document.getElementById('apiUrl').value = res.apiUrl;

  if (!res.signedIn) {
    statusMsg.textContent = 'Not signed in.';
    loginView.classList.remove('hidden');
    signedInView.classList.add('hidden');
    return;
  }

  statusMsg.textContent = `Connected to ${res.apiUrl}`;
  loginView.classList.add('hidden');
  signedInView.classList.remove('hidden');
  document.getElementById('userLabel').textContent = res.username || 'Signed in';

  const tab = await getActiveTab();
  if (tab?.url && tab.url.startsWith('http')) {
    const parsed = new URL(tab.url);
    document.getElementById('siteOrigin').value = parsed.origin;
    document.getElementById('currentSiteLabel').textContent = parsed.hostname;
    if (!document.getElementById('siteName').value) {
      document.getElementById('siteName').value = parsed.hostname;
    }
  } else {
    document.getElementById('currentSiteLabel').textContent = 'Open an http/https website to continue';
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

async function signInToExtension(method) {
  const btn = document.getElementById(method === 'secretKey' ? 'secretKeyLoginBtn' : 'loginBtn');
  const statusMsg = document.getElementById('statusMsg');
  const secretKey = document.getElementById('loginSecretKey').value.trim();
  const username = document.getElementById('loginUser').value.trim();
  const password = document.getElementById('loginPass').value;
  if (method === 'secretKey' && !secretKey) {
    statusMsg.textContent = 'Enter your Safe Passage account secret key.';
    return;
  }
  if (method === 'mobileApproval' && (!username || !password)) {
    statusMsg.textContent = 'Enter your Safe Passage username and password.';
    return;
  }
  btn.disabled = true;
  statusMsg.textContent = method === 'secretKey'
    ? 'Signing in with your account secret key...'
    : 'Signing in and sending a mobile approval request...';

  const res = await send({
    type: 'LOGIN',
    method,
    apiUrl: document.getElementById('apiUrl').value.trim(),
    username,
    password,
    secretKey,
  });

  btn.disabled = false;
  if (!res?.ok) {
    statusMsg.textContent = res?.error || 'Login failed';
    return;
  }
  document.getElementById('loginSecretKey').value = '';
  document.getElementById('loginPass').value = '';
  await refresh();
  const tab = await getActiveTab();
  if (tab?.id && tab.url?.startsWith('http')) {
    chrome.tabs.sendMessage(tab.id, { type: 'SITE_ACCESS_RETRY', signedIn: true }, () => void chrome.runtime.lastError);
  }
}

document.getElementById('loginBtn').addEventListener('click', () => signInToExtension('mobileApproval'));
document.getElementById('secretKeyLoginBtn').addEventListener('click', () => signInToExtension('secretKey'));

function updateSignInMethodPanels() {
  const method = document.querySelector('input[name="extensionSignInMethod"]:checked')?.value;
  document.getElementById('secretKeyLoginPanel').classList.toggle('hidden', method !== 'secretKey');
  document.getElementById('mobileApprovalLoginPanel').classList.toggle('hidden', method !== 'mobileApproval');
  if (method) document.getElementById('statusMsg').textContent = 'Enter the details for your selected sign-in method.';
}

document.querySelectorAll('input[name="extensionSignInMethod"]').forEach((input) => {
  input.addEventListener('change', updateSignInMethodPanels);
});

document.getElementById('logoutBtn').addEventListener('click', async () => {
  await send({ type: 'LOGOUT' });
  refresh();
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

document.getElementById('autofillTabBtn').addEventListener('click', async () => {
  const statusMsg = document.getElementById('statusMsg');
  const tab = await getActiveTab();
  if (!tab?.url || !tab.url.startsWith('http')) {
    statusMsg.textContent = 'Open an http/https site first.';
    return;
  }
  const origin = new URL(tab.url).origin;
  statusMsg.textContent = 'Verifying Safe Passage access...';
  const creds = await send({ type: 'AUTHENTICATE_AND_GET_CREDENTIALS', origin, pageUrl: tab.url });
  if (!creds?.ok) {
    statusMsg.textContent = creds?.error || 'Access denied';
    return;
  }
  chrome.tabs.sendMessage(tab.id, { type: 'AUTOFILL_NOW', username: creds.username, password: creds.password, totpCode: creds.totpCode }, (fillRes) => {
    statusMsg.textContent = fillRes?.ok ? 'Autofilled current tab.' : (fillRes?.error || 'Could not autofill page.');
  });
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
