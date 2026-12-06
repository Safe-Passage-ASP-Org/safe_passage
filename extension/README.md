# Safe Passage Browser Extension

Chrome / Edge Manifest V3 extension that offers Safe Passage approval on detected sign-in pages for saved applications. It does not require the protected site to support OIDC.

Browser-extension website protection is a Safe Passage Pro feature. Free users can continue managing saved credentials in the Safe Passage web vault within the Free plan limits.

## Install Locally (Unpacked)

1. Open `chrome://extensions` (or `edge://extensions`).
2. Enable **Developer mode**.
3. Click **Load unpacked** and select `safe_passage/extension`.

## Usage

1. Click the Safe Passage extension icon to open its side panel and sign in against `https://safe-passage-api.onrender.com` with your username and password, then approve the sign-in on your trusted mobile device. The side panel stays open as you switch browser tabs.
2. Sign in to the extension, open a site, and save its name, URL, username, password, and optional Base32 2FA secret. The extension synchronizes these entries with the backend; secrets are encrypted in the API database.
3. Sites you add are synced to your account immediately; administrator review is not required.
4. For a saved site's login page, a Safe Passage lock screen blocks the site's controls and keyboard focus. Choose **Send Mobile Approval Request** and approve on your trusted device, or enter your Safe Passage account secret key. The key is sent to the API for validation and is not stored by the extension. The extension then fills and submits saved credentials. If the site requests a saved TOTP code, the extension retrieves and submits it. Otherwise, enter the site's one-time code into the Safe Passage lock screen.
5. Registered demo applications that are not saved as extension sites are not automatically gated or autofilled. Use **Request mobile approval** in the side panel, approve on your trusted device, then complete sign-in on the demo application yourself.
6. The saved-site gate unlocks when the extension detects the site has completed sign-in. If the login fails or the site's sign-in flow is not detected, the page remains locked. Save credentials in the side panel to use them for that site. **Sign out** clears approvals and removes active gates from open tabs.

The extension detects common password, email, and one-time-code sign-in forms, sign-in controls, and signed-out messages. Some federated login flows redirect to a different domain; add that login domain as an application too if the gate does not appear there. Sign-in success detection depends on common site signals such as a sign-out control or a successful redirect; unusual flows may need site-specific detection.

This is a browser-side gate. It does not prevent access through another browser or when the extension is disabled.
