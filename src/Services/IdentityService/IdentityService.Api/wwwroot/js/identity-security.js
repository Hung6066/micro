(() => {
  // "Bảo mật tài khoản" (/Account/Security): MFA status and authenticator enrolment, passkeys,
  // recovery codes, sessions and password change through the /api/v1/auth JSON endpoints. The
  // page is cookie-authenticated, so every state-changing call carries the page CSRF token.
  const root = document.getElementById('security-root');
  if (!root) return;

  const english = root.getAttribute('data-lang') === 'en';
  const csrfToken = root.getAttribute('data-csrf-token') || '';
  const privileged = root.getAttribute('data-privileged') === 'true';
  const passkeyPolicy = root.getAttribute('data-passkey-policy') || 'warn';
  const AUTH = '/api/v1/auth';
  const LOGIN = '/Account/Login?ReturnUrl=%2FAccount%2FSecurity';
  const $ = id => document.getElementById(id);

  const text = english ? {
    loading: 'Loading…',
    ready: 'Your sign-in methods are up to date.',
    failed: 'The request failed. Try again.',
    csrf: 'This page has expired. Reload it and try again.',
    unknown: 'Unknown',
    cancel: 'Cancel',
    confirm: 'Confirm',
    totpOn: date => `On since ${date}.`,
    totpOnNoDate: 'On.',
    totpOff: 'Off. Sign-in asks only for your password unless you use a passkey.',
    totpStarted: 'Scan the code, then enter the 6-digit code to finish.',
    totpEnabled: 'The authenticator app is on. Use it the next time you sign in.',
    totpDisabled: 'The authenticator app was turned off.',
    totpDisableConfirm: 'Turn off the authenticator app? Its recovery codes stop working too.',
    totpInvalid: 'That code is not valid. Check the time on your phone and try again.',
    totpEnterCode: 'Enter the 6-digit code.',
    on: 'On',
    off: 'Off',
    passkeyCount: n => n === 0 ? 'No passkey yet.' : n === 1 ? '1 passkey.' : `${n} passkeys.`,
    passkeyName: label => `Passkey …${label}`,
    passkeyCreated: 'Added',
    passkeyUsed: 'Last used',
    passkeyRemove: 'Remove',
    passkeyRemoveConfirm: name => `Remove "${name}"? You can no longer sign in with it.`,
    passkeyRemoved: 'The passkey was removed.',
    passkeyAdded: 'The passkey was added.',
    passkeyUse: 'Use your device to continue.',
    passkeyUnsupported: 'This browser does not support passkeys.',
    passkeyCancelled: 'Passkey registration was cancelled.',
    passkeyExpired: 'The registration took too long. Try again.',
    lastPrivilegedPasskey: 'A privileged account must keep at least one passkey while the passkey policy is enforced. Register another passkey first.',
    privilegedSecondFactor: 'A privileged account must keep a second factor. Add another passkey or turn on the authenticator app first.',
    recoveryCount: n => n === 1 ? '1 recovery code left.' : `${n} recovery codes left.`,
    recoveryNone: 'Recovery codes come with the authenticator app.',
    recoveryLow: ' Generate new codes soon.',
    recoveryConfirm: 'Generate new recovery codes? The old codes stop working at once.',
    recoveryDone: 'New recovery codes were generated. Save them now.',
    sessionsCount: n => n === 1 ? '1 session.' : `${n} sessions.`,
    sessionsNone: 'No other app session.',
    sessionCurrent: 'This browser',
    sessionName: 'Session',
    sessionStarted: 'Signed in',
    sessionExpires: 'Expires',
    sessionLastSeen: 'Last active on this device',
    sessionRevoke: 'Sign out',
    sessionRevoked: 'The session was signed out.',
    sessionsRevoked: n => n === 1 ? '1 other session was signed out.' : `${n} other sessions were signed out.`,
    sessionsRevokeConfirm: 'Sign out every other session? This browser stays signed in.',
    passwordMismatch: 'The new passwords do not match.',
    passwordChanged: 'Your password was changed. Other sessions were signed out.',
    passwordRejected: 'The password was not changed: check the current password and the password rules.',
    passwordSame: 'Choose a password different from the current one.',
    stepUp: 'Confirm it is you: sign in again with your second factor, then repeat the change.'
  } : {
    loading: 'Đang tải…',
    ready: 'Thông tin đăng nhập của bạn đã được cập nhật.',
    failed: 'Không thực hiện được. Hãy thử lại.',
    csrf: 'Trang đã hết hạn. Hãy tải lại trang và thử lại.',
    unknown: 'Không xác định',
    cancel: 'Huỷ',
    confirm: 'Xác nhận',
    totpOn: date => `Đang bật từ ${date}.`,
    totpOnNoDate: 'Đang bật.',
    totpOff: 'Đang tắt. Khi đăng nhập chỉ cần mật khẩu, trừ khi bạn dùng khoá bảo mật.',
    totpStarted: 'Quét mã rồi nhập mã 6 số để hoàn tất.',
    totpEnabled: 'Đã bật ứng dụng xác thực. Hãy dùng nó ở lần đăng nhập sau.',
    totpDisabled: 'Đã tắt ứng dụng xác thực.',
    totpDisableConfirm: 'Tắt ứng dụng xác thực? Các mã khôi phục cũng sẽ không dùng được nữa.',
    totpInvalid: 'Mã không đúng. Hãy kiểm tra giờ trên điện thoại và thử lại.',
    totpEnterCode: 'Hãy nhập mã 6 số.',
    on: 'Bật',
    off: 'Tắt',
    passkeyCount: n => n === 0 ? 'Chưa có khoá bảo mật nào.' : `${n} khoá bảo mật.`,
    passkeyName: label => `Khoá bảo mật …${label}`,
    passkeyCreated: 'Thêm lúc',
    passkeyUsed: 'Dùng gần nhất',
    passkeyRemove: 'Xoá',
    passkeyRemoveConfirm: name => `Xoá "${name}"? Bạn sẽ không đăng nhập bằng khoá này được nữa.`,
    passkeyRemoved: 'Đã xoá khoá bảo mật.',
    passkeyAdded: 'Đã thêm khoá bảo mật.',
    passkeyUse: 'Hãy dùng thiết bị của bạn để tiếp tục.',
    passkeyUnsupported: 'Trình duyệt này không hỗ trợ khoá bảo mật.',
    passkeyCancelled: 'Đã huỷ đăng ký khoá bảo mật.',
    passkeyExpired: 'Quá thời gian đăng ký. Hãy thử lại.',
    lastPrivilegedPasskey: 'Tài khoản đặc quyền phải giữ ít nhất một khoá bảo mật khi chính sách khoá bảo mật đang bắt buộc. Hãy đăng ký khoá khác trước.',
    privilegedSecondFactor: 'Tài khoản đặc quyền phải giữ một yếu tố xác thực thứ hai. Hãy thêm khoá bảo mật khác hoặc bật ứng dụng xác thực trước.',
    recoveryCount: n => `Còn ${n} mã khôi phục.`,
    recoveryNone: 'Mã khôi phục đi kèm ứng dụng xác thực.',
    recoveryLow: ' Hãy sớm tạo mã mới.',
    recoveryConfirm: 'Tạo mã khôi phục mới? Các mã cũ sẽ hết hiệu lực ngay.',
    recoveryDone: 'Đã tạo mã khôi phục mới. Hãy lưu lại ngay.',
    sessionsCount: n => `${n} phiên.`,
    sessionsNone: 'Không có phiên ứng dụng nào khác.',
    sessionCurrent: 'Trình duyệt này',
    sessionName: 'Phiên',
    sessionStarted: 'Đăng nhập lúc',
    sessionExpires: 'Hết hạn',
    sessionLastSeen: 'Hoạt động gần nhất trên thiết bị',
    sessionRevoke: 'Đăng xuất',
    sessionRevoked: 'Đã đăng xuất phiên.',
    sessionsRevoked: n => `Đã đăng xuất ${n} phiên khác.`,
    sessionsRevokeConfirm: 'Đăng xuất mọi phiên khác? Trình duyệt này vẫn đăng nhập.',
    passwordMismatch: 'Hai mật khẩu mới không khớp.',
    passwordChanged: 'Đã đổi mật khẩu. Các phiên khác đã bị đăng xuất.',
    passwordRejected: 'Chưa đổi được mật khẩu: hãy kiểm tra mật khẩu hiện tại và quy tắc mật khẩu.',
    passwordSame: 'Hãy chọn mật khẩu khác mật khẩu hiện tại.',
    stepUp: 'Hãy xác nhận đó là bạn: đăng nhập lại bằng yếu tố thứ hai rồi thực hiện lại thay đổi.'
  };

  const locale = english ? 'en-GB' : 'vi-VN';
  const formatTime = value => {
    const date = new Date(value);
    if (!value || Number.isNaN(date.getTime()) || date.getUTCFullYear() < 2000) return text.unknown;
    return date.toLocaleString(locale, { dateStyle: 'medium', timeStyle: 'short' });
  };

  const status = $('security-status');
  const error = $('security-error');
  const stepUpPanel = $('stepup-panel');
  const setStatus = message => { status.textContent = message || ''; };
  const setError = message => {
    error.textContent = message || '';
    error.hidden = !message;
  };

  const element = (tag, className, content) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (content !== undefined) node.textContent = content;
    return node;
  };
  const button = (label, className, onClick) => {
    const node = element('button', className, label);
    node.type = 'button';
    node.addEventListener('click', onClick);
    return node;
  };

  const request = async (method, url, body) => {
    const headers = { 'X-CSRF-Token': csrfToken, 'Accept': 'application/json' };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    const response = await fetch(url, {
      method,
      credentials: 'same-origin',
      headers,
      body: body === undefined ? undefined : JSON.stringify(body)
    });
    if (response.status === 401) {
      window.location.assign(LOGIN);
      throw new Error('unauthorized');
    }
    return response;
  };

  const errorCodeOf = async response => {
    try {
      const payload = await response.clone().json();
      return payload.errorCode || '';
    } catch {
      return '';
    }
  };

  // Shared failure handling: step-up shows the "sign in again" panel, CSRF and the
  // privileged-account rules get their own message, everything else a generic one.
  const failureMessage = async (response, overrides) => {
    const code = await errorCodeOf(response);
    if (code === 'step_up_required' || code === 'passkey_step_up_required') {
      stepUpPanel.hidden = false;
      $('stepup-passkey').hidden = code !== 'passkey_step_up_required';
      return text.stepUp;
    }
    if (code === 'csrf_token_invalid') return text.csrf;
    if (code === 'last_privileged_passkey') return text.lastPrivilegedPasskey;
    if (code === 'privileged_second_factor_required') return text.privilegedSecondFactor;
    if (overrides && overrides[code]) return overrides[code];
    return text.failed;
  };

  const run = async (work) => {
    setError('');
    try {
      await work();
    } catch (exception) {
      if (exception instanceof Error && exception.message === 'unauthorized') return;
      setError(exception instanceof Error && exception.message && exception.message !== 'Failed to fetch'
        ? exception.message : text.failed);
    }
  };

  const confirmBox = (container, message, confirmLabel, onConfirm) => {
    container.replaceChildren();
    container.hidden = false;
    container.appendChild(element('p', '', message));
    const row = element('div', 'actions');
    const close = () => { container.hidden = true; container.replaceChildren(); };
    row.appendChild(button(confirmLabel, 'btn btn-danger', async () => { close(); await onConfirm(); }));
    row.appendChild(button(text.cancel, 'btn btn-secondary', close));
    container.appendChild(row);
  };

  const showCodes = (container, codes) => {
    container.replaceChildren(...codes.map(code => element('span', '', code)));
  };

  // ─── Authenticator app and recovery codes ───
  let mfa = { enabled: false, enrolledAt: null, recoveryCodesRemaining: 0 };

  const renderMfa = () => {
    $('totp-status').replaceChildren(
      element('span', mfa.enabled ? 'badge badge-on' : 'badge badge-off', mfa.enabled ? text.on : text.off),
      document.createTextNode(' ' + (mfa.enabled
        ? (mfa.enrolledAt ? text.totpOn(formatTime(mfa.enrolledAt)) : text.totpOnNoDate)
        : text.totpOff)));
    $('totp-enable').hidden = mfa.enabled || !$('totp-enroll').hidden;
    $('totp-disable').hidden = !mfa.enabled;
    $('recovery-regenerate').hidden = !mfa.enabled;
    $('recovery-status').textContent = mfa.enabled
      ? text.recoveryCount(mfa.recoveryCodesRemaining) + (mfa.recoveryCodesRemaining <= 2 ? text.recoveryLow : '')
      : text.recoveryNone;
  };

  const loadMfa = async () => {
    const response = await request('GET', `${AUTH}/mfa/status`);
    if (!response.ok) throw new Error(text.failed);
    mfa = await response.json();
    renderMfa();
  };

  $('totp-enable').addEventListener('click', () => run(async () => {
    const response = await request('POST', `${AUTH}/mfa/enroll`);
    if (!response.ok) { setError(await failureMessage(response)); return; }
    const enrolment = await response.json();
    const qr = $('totp-qr');
    qr.replaceChildren();
    try {
      qr.appendChild(qrSvg(enrolment.qrCodeUri));
    } catch {
      qr.hidden = true;
    }
    $('totp-secret').textContent = (enrolment.secretKey || '').replace(/(.{4})/g, '$1 ').trim();
    showCodes($('totp-codes'), enrolment.recoveryCodes || []);
    $('totp-enroll').hidden = false;
    $('totp-enable').hidden = true;
    setStatus(text.totpStarted);
    $('totp-code').focus();
  }));

  const closeEnrolment = () => {
    $('totp-enroll').hidden = true;
    $('totp-codes').replaceChildren();
    $('totp-secret').textContent = '';
    $('totp-qr').replaceChildren();
    $('totp-code').value = '';
    renderMfa();
  };
  $('totp-cancel').addEventListener('click', closeEnrolment);

  $('totp-verify').addEventListener('submit', event => {
    event.preventDefault();
    run(async () => {
      const code = $('totp-code').value.trim();
      if (!/^[0-9]{6}$/.test(code)) { setError(text.totpEnterCode); return; }
      const response = await request('POST', `${AUTH}/mfa/verify`, { code });
      if (!response.ok) {
        setError(await failureMessage(response, { invalid_totp_code: text.totpInvalid }));
        return;
      }
      closeEnrolment();
      await loadMfa();
      setStatus(text.totpEnabled);
    });
  });

  $('totp-disable').addEventListener('click', () =>
    confirmBox($('totp-confirm'), text.totpDisableConfirm, text.confirm, () => run(async () => {
      const response = await request('POST', `${AUTH}/mfa/disable`);
      if (!response.ok) { setError(await failureMessage(response)); return; }
      await loadMfa();
      await loadPasskeys();
      setStatus(text.totpDisabled);
    })));

  $('recovery-regenerate').addEventListener('click', () =>
    confirmBox($('recovery-confirm'), text.recoveryConfirm, text.confirm, () => run(async () => {
      const response = await request('POST', `${AUTH}/mfa/recovery-codes`);
      if (!response.ok) { setError(await failureMessage(response)); return; }
      const payload = await response.json();
      showCodes($('recovery-code-list'), payload.recoveryCodes || []);
      $('recovery-codes').hidden = false;
      await loadMfa();
      setStatus(text.recoveryDone);
    })));

  // ─── Passkeys ───
  const encode = value => {
    const bytes = new Uint8Array(value);
    let binary = '';
    bytes.forEach(byte => { binary += String.fromCharCode(byte); });
    return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/g, '');
  };
  const decode = value => Uint8Array.from(
    atob(value.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - value.length % 4) % 4)),
    character => character.charCodeAt(0));
  const prepare = options => {
    options.challenge = decode(options.challenge);
    if (options.user) options.user.id = decode(options.user.id);
    if (options.excludeCredentials) options.excludeCredentials.forEach(item => { item.id = decode(item.id); });
    return options;
  };
  const serialize = credential => ({
    id: credential.id,
    rawId: encode(credential.rawId),
    type: credential.type,
    response: {
      clientDataJSON: encode(credential.response.clientDataJSON),
      attestationObject: encode(credential.response.attestationObject)
    }
  });

  const renderPasskey = (passkey, count) => {
    const item = element('li', 'item');
    const name = text.passkeyName(passkey.label || '');
    item.appendChild(element('div', 'item-head', name));
    item.appendChild(element('p', 'meta', `${text.passkeyCreated}: ${formatTime(passkey.createdAt)}`));
    item.appendChild(element('p', 'meta', `${text.passkeyUsed}: ${formatTime(passkey.lastUsedAt)}`));
    const actions = element('div', 'actions');
    const panel = element('div', 'confirm');
    panel.hidden = true;
    const remove = button(text.passkeyRemove, 'btn btn-danger', () =>
      confirmBox(panel, text.passkeyRemoveConfirm(name), text.passkeyRemove, () => run(async () => {
        const response = await request('DELETE', `${AUTH}/passkeys/${encodeURIComponent(passkey.id)}`);
        if (!response.ok) { setError(await failureMessage(response)); return; }
        await loadPasskeys();
        await loadMfa();
        setStatus(text.passkeyRemoved);
      })));
    // The server refuses it anyway; say why up front.
    if (privileged && passkeyPolicy === 'enforce' && count === 1) {
      remove.disabled = true;
      remove.title = text.lastPrivilegedPasskey;
    }
    actions.appendChild(remove);
    item.appendChild(actions);
    item.appendChild(panel);
    return item;
  };

  const loadPasskeys = async () => {
    const response = await request('GET', `${AUTH}/passkeys`);
    if (!response.ok) throw new Error(text.failed);
    const payload = await response.json();
    const passkeys = payload.passkeys || [];
    $('passkey-status').textContent = text.passkeyCount(passkeys.length);
    $('passkey-list').replaceChildren(...passkeys.map(passkey => renderPasskey(passkey, passkeys.length)));
  };

  $('passkey-add').addEventListener('click', () => run(async () => {
    if (!window.PublicKeyCredential || !navigator.credentials) { setError(text.passkeyUnsupported); return; }
    const add = $('passkey-add');
    add.disabled = true;
    try {
      const start = await request('POST', `${AUTH}/passkeys/register/options`);
      if (!start.ok) { setError(await failureMessage(start)); return; }
      setStatus(text.passkeyUse);
      let credential;
      try {
        credential = await navigator.credentials.create({ publicKey: prepare(await start.json()) });
      } catch {
        setError(text.passkeyCancelled);
        return;
      }
      if (!credential) { setError(text.passkeyCancelled); return; }
      const complete = await request('POST', `${AUTH}/passkeys/register/complete`, serialize(credential));
      if (!complete.ok) {
        setError(await failureMessage(complete, { passkey_challenge_expired: text.passkeyExpired }));
        return;
      }
      await loadPasskeys();
      setStatus(text.passkeyAdded);
    } finally {
      add.disabled = false;
    }
  }));

  // ─── Sessions ───
  const renderSession = session => {
    const item = element('li', 'item');
    // The API lists live sessions only; deviceInfo is the known-device name (browser and OS).
    const head = element('div', 'item-head', session.deviceInfo || text.sessionName);
    if (session.isCurrent) head.appendChild(element('span', 'badge badge-current', text.sessionCurrent));
    item.appendChild(head);
    item.appendChild(element('p', 'meta',
      `${text.sessionStarted}: ${formatTime(session.createdAt)} · ${text.sessionExpires}: ${formatTime(session.expiresAt || session.lastActivity)}`));
    const where = [session.location, session.ipAddress].filter(Boolean).join(' · ');
    if (session.lastSeenAt || where) {
      const seen = session.lastSeenAt ? `${text.sessionLastSeen}: ${formatTime(session.lastSeenAt)}` : '';
      item.appendChild(element('p', 'meta', [seen, where].filter(Boolean).join(' · ')));
    }
    if (!session.isCurrent) {
      const actions = element('div', 'actions');
      actions.appendChild(button(text.sessionRevoke, 'btn btn-secondary', () => run(async () => {
        const response = await request('DELETE', `${AUTH}/sessions/${encodeURIComponent(session.sessionId)}`);
        if (!response.ok && response.status !== 404) { setError(await failureMessage(response)); return; }
        await loadSessions();
        setStatus(text.sessionRevoked);
      })));
      item.appendChild(actions);
    }
    return item;
  };

  const loadSessions = async () => {
    const response = await request('GET', `${AUTH}/sessions`);
    if (!response.ok) throw new Error(text.failed);
    const payload = await response.json();
    const sessions = payload.sessions || [];
    $('sessions-status').textContent = sessions.length ? text.sessionsCount(sessions.length) : text.sessionsNone;
    $('session-list').replaceChildren(...sessions.map(renderSession));
    $('sessions-revoke-others').hidden = !sessions.some(session => !session.isCurrent);
  };

  const sessionsConfirm = element('div', 'confirm');
  sessionsConfirm.hidden = true;
  $('sessions-revoke-others').insertAdjacentElement('afterend', sessionsConfirm);
  $('sessions-revoke-others').addEventListener('click', () =>
    confirmBox(sessionsConfirm, text.sessionsRevokeConfirm, text.confirm, () => run(async () => {
      const response = await request('DELETE', `${AUTH}/sessions`);
      if (!response.ok) { setError(await failureMessage(response)); return; }
      const payload = await response.json();
      await loadSessions();
      setStatus(text.sessionsRevoked(payload.revoked || 0));
    })));

  // ─── Password ───
  const passwordForm = $('password-form');
  if (passwordForm) {
    passwordForm.addEventListener('submit', event => {
      event.preventDefault();
      run(async () => {
        const currentPassword = $('current-password').value;
        const newPassword = $('new-password').value;
        if (newPassword !== $('confirm-password').value) { setError(text.passwordMismatch); return; }
        if (newPassword === currentPassword) { setError(text.passwordSame); return; }
        const response = await request('POST', `${AUTH}/change-password`, { currentPassword, newPassword });
        if (!response.ok) {
          setError(await failureMessage(response, {
            password_change_rejected: text.passwordRejected,
            password_must_change: text.passwordSame
          }));
          return;
        }
        passwordForm.reset();
        setStatus(text.passwordChanged);
      });
    });
  }

  // ─── QR code (byte mode, error correction level M) for the authenticator set-up URI ───
  // Drawn as SVG elements: no inline script or image data is needed under the page CSP.
  const ECC_PER_BLOCK_M = [-1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28];
  const BLOCKS_M = [-1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49];
  const FORMAT_BITS_M = 0;

  const rawModules = version => {
    let result = (16 * version + 128) * version + 64;
    if (version >= 2) {
      const align = Math.floor(version / 7) + 2;
      result -= (25 * align - 10) * align - 55;
      if (version >= 7) result -= 36;
    }
    return result;
  };
  const dataCodewords = version => Math.floor(rawModules(version) / 8) - ECC_PER_BLOCK_M[version] * BLOCKS_M[version];

  const gfMultiply = (x, y) => {
    let z = 0;
    for (let i = 7; i >= 0; i--) {
      z = (z << 1) ^ ((z >>> 7) * 0x11d);
      z ^= ((y >>> i) & 1) * x;
    }
    return z;
  };
  const rsDivisor = degree => {
    const result = new Array(degree).fill(0);
    result[degree - 1] = 1;
    let rootValue = 1;
    for (let i = 0; i < degree; i++) {
      for (let j = 0; j < result.length; j++) {
        result[j] = gfMultiply(result[j], rootValue);
        if (j + 1 < result.length) result[j] ^= result[j + 1];
      }
      rootValue = gfMultiply(rootValue, 0x02);
    }
    return result;
  };
  const rsRemainder = (data, divisor) => {
    const result = divisor.map(() => 0);
    data.forEach(byte => {
      const factor = byte ^ result.shift();
      result.push(0);
      divisor.forEach((coefficient, i) => { result[i] ^= gfMultiply(coefficient, factor); });
    });
    return result;
  };

  const qrMatrix = value => {
    const bytes = Array.from(new TextEncoder().encode(value));
    let version = 1;
    for (; version <= 40; version++) {
      const needed = 4 + (version < 10 ? 8 : 16) + bytes.length * 8;
      if (needed <= dataCodewords(version) * 8) break;
    }
    if (version > 40) throw new Error('too long');

    const bits = [];
    const append = (number, length) => { for (let i = length - 1; i >= 0; i--) bits.push((number >>> i) & 1); };
    append(0x4, 4);
    append(bytes.length, version < 10 ? 8 : 16);
    bytes.forEach(byte => append(byte, 8));
    const capacity = dataCodewords(version) * 8;
    append(0, Math.min(4, capacity - bits.length));
    append(0, (8 - bits.length % 8) % 8);
    for (let pad = 0xec; bits.length < capacity; pad ^= 0xec ^ 0x11) append(pad, 8);
    const data = [];
    for (let i = 0; i < bits.length; i += 8) data.push(bits.slice(i, i + 8).reduce((acc, bit) => (acc << 1) | bit, 0));

    // Error correction blocks, interleaved.
    const blockCount = BLOCKS_M[version];
    const eccLength = ECC_PER_BLOCK_M[version];
    const totalCodewords = Math.floor(rawModules(version) / 8);
    const shortBlocks = blockCount - totalCodewords % blockCount;
    const shortLength = Math.floor(totalCodewords / blockCount);
    const divisor = rsDivisor(eccLength);
    const blocks = [];
    for (let i = 0, k = 0; i < blockCount; i++) {
      const chunk = data.slice(k, k + shortLength - eccLength + (i < shortBlocks ? 0 : 1));
      k += chunk.length;
      const ecc = rsRemainder(chunk, divisor);
      if (i < shortBlocks) chunk.push(0);
      blocks.push(chunk.concat(ecc));
    }
    const codewords = [];
    for (let i = 0; i < blocks[0].length; i++) {
      blocks.forEach((block, j) => {
        if (i !== shortLength - eccLength || j >= shortBlocks) codewords.push(block[i]);
      });
    }

    const size = version * 4 + 17;
    const modules = Array.from({ length: size }, () => new Array(size).fill(false));
    const isFunction = Array.from({ length: size }, () => new Array(size).fill(false));
    const setFunction = (x, y, dark) => { modules[y][x] = dark; isFunction[y][x] = true; };
    const bit = (number, i) => ((number >>> i) & 1) !== 0;

    for (let i = 0; i < size; i++) { setFunction(6, i, i % 2 === 0); setFunction(i, 6, i % 2 === 0); }
    const finder = (cx, cy) => {
      for (let dy = -4; dy <= 4; dy++) {
        for (let dx = -4; dx <= 4; dx++) {
          const distance = Math.max(Math.abs(dx), Math.abs(dy));
          const x = cx + dx;
          const y = cy + dy;
          if (x >= 0 && x < size && y >= 0 && y < size) setFunction(x, y, distance !== 2 && distance !== 4);
        }
      }
    };
    finder(3, 3); finder(size - 4, 3); finder(3, size - 4);
    if (version > 1) {
      const count = Math.floor(version / 7) + 2;
      const step = Math.floor((version * 8 + count * 3 + 5) / (count * 4 - 4)) * 2;
      const positions = [6];
      for (let position = size - 7; positions.length < count; position -= step) positions.splice(1, 0, position);
      positions.forEach((px, i) => positions.forEach((py, j) => {
        if ((i === 0 && j === 0) || (i === 0 && j === count - 1) || (i === count - 1 && j === 0)) return;
        for (let dy = -2; dy <= 2; dy++) {
          for (let dx = -2; dx <= 2; dx++) setFunction(px + dx, py + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1);
        }
      }));
    }
    const drawFormat = mask => {
      const formatData = (FORMAT_BITS_M << 3) | mask;
      let remainder = formatData;
      for (let i = 0; i < 10; i++) remainder = (remainder << 1) ^ ((remainder >>> 9) * 0x537);
      const format = ((formatData << 10) | remainder) ^ 0x5412;
      for (let i = 0; i <= 5; i++) setFunction(8, i, bit(format, i));
      setFunction(8, 7, bit(format, 6));
      setFunction(8, 8, bit(format, 7));
      setFunction(7, 8, bit(format, 8));
      for (let i = 9; i < 15; i++) setFunction(14 - i, 8, bit(format, i));
      for (let i = 0; i < 8; i++) setFunction(size - 1 - i, 8, bit(format, i));
      for (let i = 8; i < 15; i++) setFunction(8, size - 15 + i, bit(format, i));
      setFunction(8, size - 8, true);
    };
    drawFormat(0);
    if (version >= 7) {
      let remainder = version;
      for (let i = 0; i < 12; i++) remainder = (remainder << 1) ^ ((remainder >>> 11) * 0x1f25);
      const versionBits = (version << 12) | remainder;
      for (let i = 0; i < 18; i++) {
        const dark = bit(versionBits, i);
        const a = size - 11 + i % 3;
        const b = Math.floor(i / 3);
        setFunction(a, b, dark);
        setFunction(b, a, dark);
      }
    }

    // Data in the zig-zag order.
    let index = 0;
    for (let right = size - 1; right >= 1; right -= 2) {
      if (right === 6) right = 5;
      for (let vertical = 0; vertical < size; vertical++) {
        for (let j = 0; j < 2; j++) {
          const x = right - j;
          const upward = ((right + 1) & 2) === 0;
          const y = upward ? size - 1 - vertical : vertical;
          if (!isFunction[y][x] && index < codewords.length * 8) {
            modules[y][x] = bit(codewords[index >>> 3], 7 - (index & 7));
            index++;
          }
        }
      }
    }

    const maskApplies = (mask, x, y) => {
      switch (mask) {
        case 0: return (x + y) % 2 === 0;
        case 1: return y % 2 === 0;
        case 2: return x % 3 === 0;
        case 3: return (x + y) % 3 === 0;
        case 4: return (Math.floor(x / 3) + Math.floor(y / 2)) % 2 === 0;
        case 5: return (x * y) % 2 + (x * y) % 3 === 0;
        case 6: return ((x * y) % 2 + (x * y) % 3) % 2 === 0;
        default: return ((x + y) % 2 + (x * y) % 3) % 2 === 0;
      }
    };
    const applyMask = mask => {
      for (let y = 0; y < size; y++) {
        for (let x = 0; x < size; x++) {
          if (!isFunction[y][x] && maskApplies(mask, x, y)) modules[y][x] = !modules[y][x];
        }
      }
    };
    const penalty = () => {
      let score = 0;
      const line = get => {
        let runColor = null;
        let run = 0;
        const sequence = [];
        for (let i = 0; i < size; i++) {
          const dark = get(i);
          sequence.push(dark);
          if (dark === runColor) {
            run++;
            if (run === 5) score += 3; else if (run > 5) score++;
          } else {
            runColor = dark;
            run = 1;
          }
        }
        // Finder-like 1:1:3:1:1 with four light modules on one side.
        const pattern = [true, false, true, true, true, false, true];
        for (let i = 0; i + 7 <= size; i++) {
          if (!pattern.every((value, k) => sequence[i + k] === value)) continue;
          const before = i >= 4 && [1, 2, 3, 4].every(k => !sequence[i - k]);
          const after = i + 11 <= size && [7, 8, 9, 10].every(k => !sequence[i + k]);
          if (before || after) score += 40;
        }
      };
      for (let y = 0; y < size; y++) line(x => modules[y][x]);
      for (let x = 0; x < size; x++) line(y => modules[y][x]);
      for (let y = 0; y < size - 1; y++) {
        for (let x = 0; x < size - 1; x++) {
          const color = modules[y][x];
          if (color === modules[y][x + 1] && color === modules[y + 1][x] && color === modules[y + 1][x + 1]) score += 3;
        }
      }
      const dark = modules.reduce((sum, row) => sum + row.filter(Boolean).length, 0);
      const total = size * size;
      score += (Math.ceil(Math.abs(dark * 20 - total * 10) / total) - 1) * 10;
      return score;
    };

    let bestMask = 0;
    let bestPenalty = Infinity;
    for (let mask = 0; mask < 8; mask++) {
      applyMask(mask);
      drawFormat(mask);
      const score = penalty();
      if (score < bestPenalty) { bestPenalty = score; bestMask = mask; }
      applyMask(mask);
    }
    applyMask(bestMask);
    drawFormat(bestMask);
    return modules;
  };

  const qrSvg = value => {
    const modules = qrMatrix(value);
    const border = 4;
    const size = modules.length + border * 2;
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', `0 0 ${size} ${size}`);
    svg.setAttribute('shape-rendering', 'crispEdges');
    svg.setAttribute('aria-hidden', 'true');
    const background = document.createElementNS(ns, 'rect');
    background.setAttribute('width', String(size));
    background.setAttribute('height', String(size));
    background.setAttribute('fill', '#ffffff');
    svg.appendChild(background);
    let d = '';
    modules.forEach((row, y) => row.forEach((dark, x) => {
      if (dark) d += `M${x + border},${y + border}h1v1h-1z`;
    }));
    const path = document.createElementNS(ns, 'path');
    path.setAttribute('d', d);
    path.setAttribute('fill', '#000000');
    svg.appendChild(path);
    return svg;
  };

  // ─── Start ───
  const loadAll = async () => {
    setStatus(text.loading);
    await run(async () => {
      await Promise.all([loadMfa(), loadPasskeys(), loadSessions()]);
      setStatus(text.ready);
    });
  };
  loadAll();
})();
