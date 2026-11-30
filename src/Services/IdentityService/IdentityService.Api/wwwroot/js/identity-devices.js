(() => {
  // "Thiết bị của bạn" (/Account/Devices): lists the user's known devices and answers
  // "Có phải bạn đang đăng nhập?" prompts through the /api/v1/auth JSON endpoints. The
  // page is cookie-authenticated, so every state-changing call carries the page CSRF token.
  const root = document.getElementById('devices-root');
  if (!root) return;

  const english = root.getAttribute('data-lang') === 'en';
  const csrfToken = root.getAttribute('data-csrf-token') || '';
  const list = document.getElementById('device-list');
  const status = document.getElementById('devices-status');
  const error = document.getElementById('devices-error');
  const promptPanel = document.getElementById('prompt-panel');
  const promptList = document.getElementById('prompt-list');
  const DEVICES = '/api/v1/auth/devices';
  const PROMPTS = '/api/v1/auth/sign-in-prompts';
  const LOGIN = '/Account/Login?ReturnUrl=%2FAccount%2FDevices';
  const PROMPT_POLL_MS = 5000;

  const text = english ? {
    loading: 'Loading…',
    empty: 'No devices yet. A session that began before device tracking was turned on is not listed: sign out and sign in again to add this device.',
    count: n => n === 1 ? '1 device' : `${n} devices`,
    thisDevice: 'This device',
    trusted: 'Trusted',
    notTrusted: 'Not trusted',
    unknown: 'Unknown',
    location: 'Approximate location',
    network: 'IP network',
    lastSeen: 'Last active',
    sessions: n => n === 1 ? '1 active session' : `${n} active sessions`,
    noSessions: 'No active session',
    rename: 'Rename',
    save: 'Save',
    cancel: 'Cancel',
    signOut: 'Sign out',
    remove: 'Remove device',
    confirmSignOut: name => `Sign out "${name}"? Every session of this device ends now.`,
    confirmRemove: name => `Remove "${name}"? It is signed out and its next sign-in counts as a new device.`,
    confirmSignOutThis: 'This is the device you are using: you will be signed out here.',
    confirm: 'Confirm',
    renamed: 'Device renamed.',
    signedOut: 'The device was signed out.',
    removed: 'The device was removed.',
    nameInvalid: 'Enter a name of 1 to 80 characters.',
    failed: 'The request failed. Try again.',
    csrf: 'This page has expired. Reload it and try again.',
    promptText: (name, where, ip) => `${name} · ${where} · ${ip}. If this is you, choose the number shown on that device.`,
    promptDeny: 'No, it is not me',
    approved: 'Sign-in approved.',
    denied: 'Sign-in refused. If it was not you, change your password.',
    mismatch: 'Wrong number: the sign-in was refused.',
    closed: 'This request has already been answered or has expired.',
    notTrustedPrompt: 'Only a trusted device can answer this request.'
  } : {
    loading: 'Đang tải…',
    empty: 'Chưa có thiết bị nào. Phiên đăng nhập bắt đầu trước khi bật theo dõi thiết bị sẽ không hiện ở đây: hãy đăng xuất rồi đăng nhập lại để thêm thiết bị này.',
    count: n => `${n} thiết bị`,
    thisDevice: 'Thiết bị này',
    trusted: 'Tin cậy',
    notTrusted: 'Chưa tin cậy',
    unknown: 'Không xác định',
    location: 'Vị trí gần đúng',
    network: 'Mạng IP',
    lastSeen: 'Hoạt động gần nhất',
    sessions: n => `${n} phiên đang hoạt động`,
    noSessions: 'Không có phiên đang hoạt động',
    rename: 'Đổi tên',
    save: 'Lưu',
    cancel: 'Huỷ',
    signOut: 'Đăng xuất',
    remove: 'Xoá thiết bị',
    confirmSignOut: name => `Đăng xuất "${name}"? Mọi phiên của thiết bị này sẽ kết thúc ngay.`,
    confirmRemove: name => `Xoá "${name}"? Thiết bị sẽ bị đăng xuất và lần đăng nhập sau được coi là thiết bị mới.`,
    confirmSignOutThis: 'Đây là thiết bị bạn đang dùng: bạn sẽ bị đăng xuất tại đây.',
    confirm: 'Xác nhận',
    renamed: 'Đã đổi tên thiết bị.',
    signedOut: 'Đã đăng xuất thiết bị.',
    removed: 'Đã xoá thiết bị.',
    nameInvalid: 'Hãy nhập tên dài từ 1 đến 80 ký tự.',
    failed: 'Không thực hiện được. Hãy thử lại.',
    csrf: 'Trang đã hết hạn. Hãy tải lại trang và thử lại.',
    promptText: (name, where, ip) => `${name} · ${where} · ${ip}. Nếu đó là bạn, hãy chọn đúng số đang hiển thị trên thiết bị đó.`,
    promptDeny: 'Không, đó không phải tôi',
    approved: 'Đã xác nhận đăng nhập.',
    denied: 'Đã từ chối đăng nhập. Nếu không phải bạn, hãy đổi mật khẩu.',
    mismatch: 'Sai số: lần đăng nhập đã bị từ chối.',
    closed: 'Yêu cầu này đã được trả lời hoặc đã hết hạn.',
    notTrustedPrompt: 'Chỉ thiết bị tin cậy mới trả lời được yêu cầu này.'
  };

  const locale = english ? 'en-GB' : 'vi-VN';
  const formatTime = value => {
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return text.unknown;
    return date.toLocaleString(locale, { dateStyle: 'medium', timeStyle: 'short' });
  };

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

  const failureMessage = async response => {
    const code = await errorCodeOf(response);
    if (code === 'csrf_token_invalid') return text.csrf;
    if (response.status === 400) return text.nameInvalid;
    return text.failed;
  };

  // ─── Devices ───
  const renderDevice = device => {
    const item = element('li', 'device');
    item.dataset.deviceId = device.id;
    const name = device.name || text.unknown;

    const head = element('div', 'device-head');
    head.appendChild(element('span', 'device-name', name));
    if (device.isCurrent) head.appendChild(element('span', 'badge badge-current', text.thisDevice));
    head.appendChild(element('span', device.trusted ? 'badge badge-trusted' : 'badge badge-untrusted',
      device.trusted ? text.trusted : text.notTrusted));
    item.appendChild(head);

    item.appendChild(element('p', 'meta', `${device.browser || text.unknown} · ${device.os || text.unknown}`));
    item.appendChild(element('p', 'meta', `${text.location}: ${device.approximateLocation || text.unknown}`));
    item.appendChild(element('p', 'meta', `${text.network}: ${device.lastIpMasked || text.unknown}`));
    item.appendChild(element('p', 'meta', `${text.lastSeen}: ${formatTime(device.lastSeenAt)}`));
    item.appendChild(element('p', 'meta', device.activeSessions > 0 ? text.sessions(device.activeSessions) : text.noSessions));

    const actions = element('div', 'actions');
    const panel = element('div');
    const clearPanel = () => { panel.replaceChildren(); };

    actions.appendChild(button(text.rename, 'btn btn-secondary', () => {
      clearPanel();
      const form = element('form', 'rename');
      const input = element('input');
      input.type = 'text';
      input.maxLength = 80;
      input.value = name;
      input.setAttribute('aria-label', text.rename);
      form.appendChild(input);
      const save = element('button', 'btn', text.save);
      save.type = 'submit';
      form.appendChild(save);
      form.appendChild(button(text.cancel, 'btn btn-secondary', clearPanel));
      form.addEventListener('submit', async event => {
        event.preventDefault();
        const value = input.value.trim();
        if (!value || value.length > 80) { setError(text.nameInvalid); return; }
        save.disabled = true;
        await act(() => request('PUT', `${DEVICES}/${encodeURIComponent(device.id)}`, { name: value }), text.renamed, false);
        save.disabled = false;
      });
      panel.appendChild(form);
      input.focus();
    }));

    const confirmStep = (message, confirmLabel, run) => {
      clearPanel();
      const box = element('div', 'confirm');
      box.appendChild(element('p', '', message));
      if (device.isCurrent) box.appendChild(element('p', '', text.confirmSignOutThis));
      const row = element('div', 'actions');
      row.appendChild(button(confirmLabel, 'btn btn-danger', run));
      row.appendChild(button(text.cancel, 'btn btn-secondary', clearPanel));
      box.appendChild(row);
      panel.appendChild(box);
    };

    actions.appendChild(button(text.signOut, 'btn btn-secondary', () =>
      confirmStep(text.confirmSignOut(name), text.signOut, () =>
        act(() => request('POST', `${DEVICES}/${encodeURIComponent(device.id)}/sign-out`), text.signedOut, device.isCurrent))));
    actions.appendChild(button(text.remove, 'btn btn-danger', () =>
      confirmStep(text.confirmRemove(name), text.remove, () =>
        act(() => request('DELETE', `${DEVICES}/${encodeURIComponent(device.id)}`), text.removed, device.isCurrent))));

    item.appendChild(actions);
    item.appendChild(panel);
    return item;
  };

  const act = async (send, successMessage, leavesThisDevice) => {
    setError('');
    try {
      const response = await send();
      if (!response.ok) {
        setError(await failureMessage(response));
        return;
      }
      if (leavesThisDevice) {
        window.location.assign(LOGIN);
        return;
      }
      setStatus(successMessage);
      await loadDevices(false);
    } catch (exception) {
      if (exception instanceof Error && exception.message === 'unauthorized') return;
      setError(text.failed);
    }
  };

  const loadDevices = async announce => {
    if (announce) setStatus(text.loading);
    try {
      const response = await request('GET', DEVICES);
      if (!response.ok) { setError(text.failed); return; }
      const devices = await response.json();
      list.replaceChildren(...devices.map(renderDevice));
      if (announce) setStatus(devices.length ? text.count(devices.length) : text.empty);
    } catch (exception) {
      if (exception instanceof Error && exception.message === 'unauthorized') return;
      setError(text.failed);
    }
  };

  // ─── "Có phải bạn đang đăng nhập?" ───
  const answerPrompt = async (prompt, url, body, controls) => {
    controls.forEach(control => { control.disabled = true; });
    setError('');
    try {
      const response = await request('POST', url, body);
      if (response.ok) {
        setStatus(body === undefined ? text.denied : text.approved);
      } else {
        const code = await errorCodeOf(response);
        setError(code === 'sign_in_prompt_mismatch' ? text.mismatch
          : code === 'sign_in_prompt_closed' ? text.closed
          : code === 'trusted_device_required' ? text.notTrustedPrompt
          : code === 'csrf_token_invalid' ? text.csrf
          : text.failed);
      }
    } catch (exception) {
      if (exception instanceof Error && exception.message === 'unauthorized') return;
      setError(text.failed);
    }
    shownPrompts = '';
    await loadPrompts();
    await loadDevices(false);
  };

  const renderPrompt = prompt => {
    const item = element('div', 'prompt');
    item.appendChild(element('p', '', text.promptText(
      prompt.deviceName || `${prompt.browser || text.unknown} · ${prompt.os || text.unknown}`,
      prompt.approximateLocation || text.unknown,
      prompt.lastIpMasked || text.unknown)));
    const choices = element('div', 'choices');
    const controls = [];
    (prompt.choices || []).forEach(number => {
      const choice = button(String(number), 'choice', () =>
        answerPrompt(prompt, `${PROMPTS}/${encodeURIComponent(prompt.id)}/approve`, { number }, controls));
      choice.setAttribute('aria-label', String(number));
      controls.push(choice);
      choices.appendChild(choice);
    });
    item.appendChild(choices);
    const deny = button(text.promptDeny, 'btn btn-danger', () =>
      answerPrompt(prompt, `${PROMPTS}/${encodeURIComponent(prompt.id)}/deny`, undefined, controls));
    controls.push(deny);
    item.appendChild(deny);
    return item;
  };

  let shownPrompts = '';
  const loadPrompts = async () => {
    try {
      const response = await request('GET', PROMPTS);
      if (!response.ok) return;
      const prompts = await response.json();
      const signature = prompts.map(prompt => prompt.id).join(',');
      if (signature === shownPrompts) return;
      shownPrompts = signature;
      promptList.replaceChildren(...prompts.map(renderPrompt));
      promptPanel.hidden = prompts.length === 0;
    } catch {
      // The next poll tries again.
    }
  };

  let timer = null;
  const startPolling = () => {
    if (timer !== null) return;
    loadPrompts();
    timer = window.setInterval(loadPrompts, PROMPT_POLL_MS);
  };
  const stopPolling = () => {
    if (timer === null) return;
    window.clearInterval(timer);
    timer = null;
  };
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') startPolling(); else stopPolling();
  });

  loadDevices(true);
  if (document.visibilityState === 'visible') startPolling();
})();
