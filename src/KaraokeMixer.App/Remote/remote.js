'use strict';
(() => {
  const words = {
    'zh-TW': {
      title:'手機遙控',subtitle:'阿Q K歌 · 同區域網路',language:'語言',theme:'主題',light:'淺色',dark:'深色',pairTitle:'連接你的電腦',pairHint:'在電腦程式開啟手機遙控，掃描 QR Code，或輸入畫面上的 8 位配對碼。',pairCode:'配對碼',pair:'配對',mixer:'音量與監聽',micGain:'麥克風音量',micBoostDb:'麥克風額外增益',micBoostHint:'+0% 不加強；增益僅作用於人聲，限幅無法修復原本失真的收音，底噪也會放大。',musicGain:'伴奏輸出（聽眾）',musicMonitorGain:'伴奏監聽（自己）',masterGain:'混音輸出（聽眾）',musicDbHint:'100% 為原始音量，0% 為靜音；支援小數細調。',muted:'靜音',externalVolumeHint:'一般外部瀏覽器的音量，請在該播放器或 Windows 音量混音器調整；調整也可能影響聽眾。',musicMonitorUnavailable:'此瀏覽器模式直接播放，播放器音量也可能影響聽眾。請調整播放器音量，或在電腦停止混音後啟用獨立監聽相容模式。',micMute:'麥克風靜音',musicMute:'伴奏輸出靜音',monitorMic:'監聽麥克風',effects:'音效',echo:'回音',key:'伴奏升降 Key',playback:'播放控制',play:'播放',pause:'暫停',rewind:'回到開頭',seek:'播放進度',seekHint:'進度控制限本機歌曲。',recording:'錄音',recordStart:'開始錄音',recordStop:'停止錄音',httpWarning:'同區網遙控使用 HTTP，未加密；請只在可信任的私人網路使用。',footer:'手機斷線不影響電腦混音及錄音。可在電腦關閉遙控或撤銷配對。',waiting:'尚未配對',connecting:'連線中…',online:'已連線',offline:'連線中斷，正在確認電腦狀態…',pairing:'正在配對…',pairInvalid:'配對碼錯誤、已失效或已使用。請在電腦取得新碼。',pairLength:'請輸入 8 位配對碼。',sessionEnded:'配對已失效，請重新配對。',limited:'操作太頻繁，請稍後手動重試。',conflict:'電腦狀態已變更，已重新讀取。請確認後再操作。',failed:'無法完成操作，請稍後重試。',uncertain:'連線中斷，操作結果尚未確認；不會自動重送。',engineOff:'請先在電腦開始混音，才能播放及錄音。',engineReady:'電腦混音運作中。',engineBusy:'電腦正在處理操作，請稍候。',recordIdle:'尚未錄音',recordActive:'錄音中',recordStartConfirm:'確定開始錄音？錄音檔會儲存在電腦。',recordStopConfirm:'確定停止並儲存這次錄音？'
    },
    'zh-CN': {
      title:'手机遥控',subtitle:'阿Q K歌 · 同一局域网',language:'语言',theme:'主题',light:'浅色',dark:'深色',pairTitle:'连接你的电脑',pairHint:'在电脑程序开启手机遥控，扫描二维码，或输入画面上的 8 位配对码。',pairCode:'配对码',pair:'配对',mixer:'音量与监听',micGain:'麦克风音量',micBoostDb:'麦克风额外增益',micBoostHint:'+0% 不增强；增益仅作用于人声，限幅无法修复原本失真的录音，底噪也会放大。',musicGain:'伴奏输出（听众）',musicMonitorGain:'伴奏监听（自己）',masterGain:'混音输出（听众）',musicDbHint:'100% 为原始音量，0% 为静音；支持小数微调。',muted:'静音',externalVolumeHint:'普通外部浏览器的音量，请在该播放器或 Windows 音量混合器中调整；调整也可能影响听众。',musicMonitorUnavailable:'此浏览器模式直接播放，播放器音量也可能影响听众。请调整播放器音量，或在电脑停止混音后启用独立监听兼容模式。',micMute:'麦克风静音',musicMute:'伴奏输出静音',monitorMic:'监听麦克风',effects:'音效',echo:'回声',key:'伴奏升降 Key',playback:'播放控制',play:'播放',pause:'暂停',rewind:'回到开头',seek:'播放进度',seekHint:'进度控制仅限本地歌曲。',recording:'录音',recordStart:'开始录音',recordStop:'停止录音',httpWarning:'局域网遥控使用 HTTP，未加密；请仅在可信任的私人网络使用。',footer:'手机断线不影响电脑混音和录音。可在电脑关闭遥控或撤销配对。',waiting:'尚未配对',connecting:'连接中…',online:'已连接',offline:'连接中断，正在确认电脑状态…',pairing:'正在配对…',pairInvalid:'配对码错误、已失效或已使用。请在电脑获取新码。',pairLength:'请输入 8 位配对码。',sessionEnded:'配对已失效，请重新配对。',limited:'操作太频繁，请稍后手动重试。',conflict:'电脑状态已变更，已重新读取。请确认后再操作。',failed:'无法完成操作，请稍后重试。',uncertain:'连接中断，操作结果尚未确认；不会自动重发。',engineOff:'请先在电脑开始混音，才能播放和录音。',engineReady:'电脑混音运行中。',engineBusy:'电脑正在处理操作，请稍候。',recordIdle:'尚未录音',recordActive:'录音中',recordStartConfirm:'确定开始录音？录音文件会保存在电脑。',recordStopConfirm:'确定停止并保存本次录音？'
    },
    en: {
      title:'Phone remote',subtitle:'阿Q Karaoke · Local network',language:'Language',theme:'Theme',light:'Light',dark:'Dark',pairTitle:'Connect to your computer',pairHint:'Enable phone remote on your computer. Scan its QR code or enter the 8-character pairing code.',pairCode:'Pairing code',pair:'Pair',mixer:'Volume and monitoring',micGain:'Microphone volume',micBoostDb:'Extra microphone gain',micBoostHint:'+0% adds no gain. Boost affects voice only and also raises noise. Limiting cannot repair an already clipped input.',musicGain:'Music output (audience)',musicMonitorGain:'Music monitor (me)',masterGain:'Mix output (audience)',musicDbHint:'100% is the original level. 0% is silent. Decimal percentages allow fine adjustment.',muted:'Muted',externalVolumeHint:'For a normal external browser, use its player or the Windows volume mixer; those adjustments may also affect the audience.',musicMonitorUnavailable:'This browser mode plays audio directly. Player volume may also affect the audience. Adjust it in the player, or stop mixing on the computer and enable independent-monitor compatibility mode.',micMute:'Mute microphone',musicMute:'Mute music output',monitorMic:'Monitor microphone',effects:'Effects',echo:'Echo',key:'Music key',playback:'Playback',play:'Play',pause:'Pause',rewind:'Back to start',seek:'Playback position',seekHint:'Seeking is available for local songs only.',recording:'Recording',recordStart:'Start recording',recordStop:'Stop recording',httpWarning:'Local remote control uses unencrypted HTTP. Use it only on a trusted private network.',footer:'Disconnecting your phone does not interrupt mixing or recording. Disable remote control or revoke pairing on the computer.',waiting:'Not paired',connecting:'Connecting…',online:'Connected',offline:'Disconnected. Checking the computer status…',pairing:'Pairing…',pairInvalid:'The pairing code is invalid, expired, or already used. Get a new code on the computer.',pairLength:'Enter the 8-character pairing code.',sessionEnded:'Your pairing has expired. Please pair again.',limited:'Too many requests. Wait and try again manually.',conflict:'The computer state changed and has been refreshed. Check it before trying again.',failed:'The operation could not be completed. Please try again later.',uncertain:'Connection lost. The operation result is unknown; it will not be resent automatically.',engineOff:'Start mixing on the computer to enable playback and recording.',engineReady:'Mixing is running on the computer.',engineBusy:'The computer is busy. Please wait.',recordIdle:'Not recording',recordActive:'Recording',recordStartConfirm:'Start recording? The files will be saved on the computer.',recordStopConfirm:'Stop and save this recording?'
    }
  };
  Object.assign(words['zh-TW'], { micGateEnabled:'啟用麥克風噪音門',micGateThresholdDb:'噪音門門檻',micGateHint:'低於門檻的麥克風聲音會平滑關閉；門檻太高可能切掉輕聲或句尾。',micInputDb:'原始輸入',micGateDisabled:'噪音門已關閉',micGateOpen:'噪音門開啟，人聲通過',micGateClosed:'噪音門關閉，抑制底噪',micGateNotRunning:'尚未開始混音' });
  Object.assign(words['zh-CN'], { micGateEnabled:'启用麦克风噪声门',micGateThresholdDb:'噪声门阈值',micGateHint:'低于阈值的麦克风声音会平滑关闭；阈值太高可能切掉轻声或句尾。',micInputDb:'原始输入',micGateDisabled:'噪声门已关闭',micGateOpen:'噪声门打开，人声通过',micGateClosed:'噪声门关闭，抑制底噪',micGateNotRunning:'尚未开始混音' });
  Object.assign(words.en, { micGateEnabled:'Enable microphone noise gate',micGateThresholdDb:'Noise gate threshold',micGateHint:'Microphone sound below the threshold fades out smoothly. A high threshold may cut off quiet speech or word endings.',micInputDb:'Raw input',micGateDisabled:'Noise gate disabled',micGateOpen:'Gate open: voice passes through',micGateClosed:'Gate closed: noise reduced',micGateNotRunning:'Mixing has not started' });
  Object.assign(words['zh-TW'], {musicOffsetMs:'伴奏時間偏移（OFFSET）',musicOffsetHint:'0～2000 ms；只延後聽眾伴奏與混音錄音，自己的伴奏監聽及乾麥克風軌不變。',resetOffset:'歸零'});
  Object.assign(words['zh-CN'], {musicOffsetMs:'伴奏时间偏移（OFFSET）',musicOffsetHint:'0～2000 ms；仅延后听众伴奏与混音录音，自己的伴奏监听及干麦克风轨不变。',resetOffset:'归零'});
  Object.assign(words.en, {musicOffsetMs:'Music timing offset (audience)',musicOffsetHint:'0–2000 ms. Delays audience music and the mixed recording only. Your music monitor and dry microphone track stay unchanged.',resetOffset:'Reset offset'});
  const $ = id => document.getElementById(id);
  const gains = ['micGain','micBoostDb','micGateThresholdDb','musicGain','musicMonitorGain','musicOffsetMs','masterGain','echo','key'];
  const toggles = ['micMute','musicMute','monitorMic'];
  const checkboxes = ['micGateEnabled'];
  const dragging = new Set();
  let language = navigator.language.toLowerCase().startsWith('zh') ? (navigator.language.toLowerCase().includes('cn') ? 'zh-CN' : 'zh-TW') : 'en';
  let theme = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
  let csrf = '', paired = false, online = false, pending = false, pairing = false, polling = false;
  let state = null, connectionKey = 'waiting', noticeKey = '';
  const t = key => words[language][key] || key;
  const gainText = value => new Intl.NumberFormat(language, { maximumFractionDigits:4 }).format(Number(value)) + '%';
  const gateDbText = value => new Intl.NumberFormat(language, { maximumFractionDigits:1 }).format(value) + ' dB';

  function controlText(id, value) {
    const number = Number(value);
    if (id === 'musicOffsetMs') return number + ' ms';
    if (id === 'micGateThresholdDb') return gateDbText(number);
    if (id === 'micBoostDb') return '+' + new Intl.NumberFormat(language, { maximumFractionDigits:2 }).format(100 * (10 ** (number / 20) - 1)) + '%';
    if (id === 'key') return (number > 0 ? '+' : '') + number;
    return gainText(number);
  }

  function localize() {
    document.documentElement.lang = language === 'zh-TW' ? 'zh-Hant' : language === 'zh-CN' ? 'zh-Hans' : 'en';
    document.documentElement.dataset.theme = theme;
    document.title = '阿Q K歌 · ' + t('title');
    document.querySelectorAll('[data-i18n]').forEach(element => { element.textContent = t(element.dataset.i18n); });
    $('language').value = language;
    $('theme').value = theme;
    $('connection').textContent = t(connectionKey);
    $('notice').textContent = noticeKey ? t(noticeKey) : '';
    if (state) renderState();
  }
  function notice(key) { noticeKey = key; $('notice').textContent = key ? t(key) : ''; }
  function connection(key) {
    connectionKey = key;
    $('connection').textContent = t(key);
    $('connection').dataset.status = key === 'online' ? 'online' : key === 'offline' ? 'offline' : 'waiting';
  }
  function time(seconds) {
    const value = Math.max(0, Math.floor(Number(seconds) || 0));
    const h = Math.floor(value / 3600), m = Math.floor(value % 3600 / 60), s = value % 60;
    return h ? `${h}:${String(m).padStart(2,'0')}:${String(s).padStart(2,'0')}` : `${m}:${String(s).padStart(2,'0')}`;
  }
  function lockControls() {
    const locked = !paired || !online || pending || !state || state.busy;
    document.querySelectorAll('[data-command]').forEach(element => { element.disabled = locked; });
    $('language').disabled = paired && locked;
    $('theme').disabled = paired && locked;
    if (!locked) {
      $('key').disabled = !state.canChangeKey;
      $('monitorMic').disabled = !state.canMonitor;
      $('musicMonitorGain').disabled = state.canMusicMonitor === false;
      ['play','pause'].forEach(id => { $(id).disabled = !state.running || !state.canPlay; });
      ['seek','rewind'].forEach(id => { $(id).disabled = !state.running || !state.canPlay || !state.localSource || !(state.duration > 0); });
      $('recordStart').disabled = !state.running || state.recording;
      $('recordStop').disabled = !state.recording;
    }
    $('pairButton').disabled = pairing;
    $('pairCode').disabled = pairing;
  }
  function renderState() {
    if (!state) return;
    $('externalVolumeHint').hidden = state.canMusicMonitor !== false || state.localSource;
    gains.forEach(id => {
      if (!dragging.has(id)) {
        const value = state[id] ?? (id === 'micGateThresholdDb' ? -45 : 0);
        $(id).value = value;
        $(id + 'Value').textContent = controlText(id, value);
        $(id).setAttribute('aria-valuetext', controlText(id, value));
      }
    });
    toggles.forEach(id => $(id).setAttribute('aria-pressed', String(state[id])));
    checkboxes.forEach(id => { $(id).checked = state[id]; });
    $('micInputDbValue').textContent = new Intl.NumberFormat(language, { minimumFractionDigits:1, maximumFractionDigits:1 }).format(state.micInputDb) + ' dBFS';
    $('micGateStatus').textContent = t(!state.running ? 'micGateNotRunning' : !state.micGateEnabled ? 'micGateDisabled' : state.micGateOpen ? 'micGateOpen' : 'micGateClosed');
    if (!dragging.has('seek')) {
      $('seek').max = Math.max(1, Number(state.duration) || 0);
      $('seek').value = Math.max(0, Math.min(state.position, state.duration || 0));
      $('positionValue').textContent = time(state.position);
    }
    $('durationValue').textContent = time(state.duration);
    $('musicMonitorUnavailable').hidden = state.canMusicMonitor !== false;
    $('recordTime').textContent = time(state.recordSeconds);
    $('recordTime').classList.toggle('recording', state.recording);
    $('recordStatus').textContent = t(state.recording ? 'recordActive' : 'recordIdle');
    $('engineHint').textContent = t(state.busy ? 'engineBusy' : state.running ? 'engineReady' : 'engineOff');
    lockControls();
  }
  function acceptState(next) {
    if (!next || !Number.isSafeInteger(next.revision) || !words[next.language] || !['light','dark'].includes(next.theme)) throw new Error('Invalid state');
    if (['position','duration','recordSeconds','micInputDb',...gains].some(key => typeof next[key] !== 'number' || !Number.isFinite(next[key])) || ['running','recording','busy','localSource','canPlay','micGateOpen',...toggles,...checkboxes].some(key => typeof next[key] !== 'boolean')) throw new Error('Invalid state');
    if (next.micGateThresholdDb < -80 || next.micGateThresholdDb > -10 || next.micInputDb < -100 || next.micInputDb > 12) throw new Error('Invalid gate state');
    if (!Number.isInteger(next.musicOffsetMs) || next.musicOffsetMs < 0 || next.musicOffsetMs > 2000) throw new Error('Invalid offset state');
    if (state && next.revision < state.revision) return;
    state = next; language = next.language; theme = next.theme;
    online = true; connection('online'); localize(); lockControls();
  }
  function endSession() {
    paired = false; online = false; csrf = ''; state = null; dragging.clear();
    $('controls').hidden = true; $('pairCard').hidden = false;
    connection('waiting'); notice('sessionEnded'); lockControls();
  }
  function disconnected(message) {
    online = false; dragging.clear(); connection('offline');
    if (message) notice(message);
    lockControls();
  }
  async function request(path, options = {}) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 8000);
    try {
      const headers = { ...options.headers };
      if (path.startsWith('/api/')) headers['X-Remote-Token'] = csrf;
      return await fetch(path, { ...options, headers, credentials:'same-origin', cache:'no-store', redirect:'error', signal:controller.signal });
    } finally { clearTimeout(timer); }
  }
  async function refresh() {
    if (!paired || pending || polling) return;
    polling = true;
    try {
      const response = await request('/api/state');
      if (response.status === 401) { endSession(); return; }
      if (response.status === 429) { disconnected('limited'); return; }
      if (!response.ok) throw new Error('State unavailable');
      const next = await response.json();
      if (paired && !pending) acceptState(next);
    } catch (_) { if (paired) disconnected(); }
    finally { polling = false; }
  }
  function uuid() {
    if (typeof crypto.randomUUID === 'function') return crypto.randomUUID();
    const bytes = new Uint8Array(16); crypto.getRandomValues(bytes);
    bytes[6] = (bytes[6] & 15) | 64; bytes[8] = (bytes[8] & 63) | 128;
    const h = Array.from(bytes, value => value.toString(16).padStart(2,'0')).join('');
    return `${h.slice(0,8)}-${h.slice(8,12)}-${h.slice(12,16)}-${h.slice(16,20)}-${h.slice(20)}`;
  }
  async function command(action, value) {
    if (!paired || !online || pending || !state || state.busy) { renderState(); return; }
    pending = true; notice(''); lockControls();
    let conflict = false;
    try {
      const payload = { id:uuid(), expectedRevision:state.revision, action };
      if (value !== undefined) payload.value = value;
      const response = await request('/api/command', { method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify(payload) });
      if (response.status === 401) { endSession(); return; }
      if (response.status === 409) { online = false; conflict = true; notice('conflict'); return; }
      if (response.status === 429) { notice('limited'); return; }
      if (!response.ok) { if (response.status >= 500) disconnected('uncertain'); else notice('failed'); return; }
      acceptState(await response.json());
    } catch (_) { disconnected('uncertain'); }
    finally {
      pending = false; renderState(); lockControls();
      if (conflict) await refresh();
    }
  }
  async function pair(code, fromFragment = false) {
    if (pairing) return;
    if (!code || (!fromFragment && code.length !== 8)) { notice('pairLength'); return; }
    pairing = true; notice(''); connection('pairing'); lockControls();
    try {
      const response = await request('/pair', { method:'POST', headers:{'Content-Type':'application/json'}, body:JSON.stringify({code}) });
      if (!response.ok) { connection('waiting'); notice(response.status === 429 ? 'limited' : response.status === 400 || response.status === 401 ? 'pairInvalid' : 'failed'); return; }
      const result = await response.json();
      if (!result || typeof result.csrf !== 'string' || !result.csrf) throw new Error('Invalid session');
      csrf = result.csrf; paired = true; state = null; $('pairCode').value = '';
      $('pairCard').hidden = true; $('controls').hidden = false;
      connection('connecting'); await refresh();
    } catch (_) { disconnected('failed'); }
    finally { pairing = false; lockControls(); }
  }

  $('pairForm').addEventListener('submit', event => { event.preventDefault(); pair($('pairCode').value.trim()); });
  ['language','theme'].forEach(id => {
    $(id).addEventListener('change', () => {
      const value = $(id).value;
      if (paired) { command(id, value); return; }
      if (id === 'language') language = value; else theme = value;
      localize();
    });
  });
  [...gains, 'seek'].forEach(id => {
    const element = $(id);
    element.addEventListener('pointerdown', () => dragging.add(id));
    element.addEventListener('input', () => {
      dragging.add(id);
      if (id === 'seek') $('positionValue').textContent = time(element.value);
      else $(id + 'Value').textContent = controlText(id, element.value);
      if (id !== 'seek') element.setAttribute('aria-valuetext', controlText(id, element.value));
    });
    element.addEventListener('change', () => { const value = Number(element.value); dragging.delete(id); command(id, value); });
    element.addEventListener('pointerup', () => setTimeout(() => { if (dragging.delete(id)) renderState(); }, 0));
    element.addEventListener('pointercancel', () => { dragging.delete(id); renderState(); });
    element.addEventListener('blur', () => { dragging.delete(id); renderState(); });
  });
  $('musicOffsetReset').addEventListener('click', () => command('musicOffsetMs', 0));
  toggles.forEach(id => $(id).addEventListener('click', () => { if (state) command(id, !state[id]); }));
  checkboxes.forEach(id => $(id).addEventListener('change', () => { if (state) command(id, $(id).checked); }));
  ['play','pause','rewind'].forEach(id => $(id).addEventListener('click', () => command(id)));
  ['recordStart','recordStop'].forEach(id => $(id).addEventListener('click', () => { if (confirm(t(id + 'Confirm'))) command(id); }));
  window.addEventListener('offline', () => { if (paired) disconnected(); });
  window.addEventListener('online', () => { if (paired) refresh(); });
  document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
  localize(); lockControls();
  const fragmentCode = new URLSearchParams(location.hash.slice(1)).get('pair');
  if (location.hash) history.replaceState(null, '', location.pathname + location.search);
  async function start() {
    if (fragmentCode) { await pair(fragmentCode, true); return; }
    connection('connecting');
    try {
      const response = await request('/session');
      if (response.status === 401) { connection('waiting'); return; }
      if (!response.ok) throw new Error('Session unavailable');
      const result = await response.json();
      if (!result || typeof result.csrf !== 'string' || !result.csrf) throw new Error('Invalid session');
      csrf = result.csrf; paired = true;
      $('pairCard').hidden = true; $('controls').hidden = false;
      await refresh();
    } catch (_) { connection('waiting'); notice('failed'); }
    finally { lockControls(); }
  }
  start();
  setInterval(() => { if (!document.hidden) refresh(); }, 1000);
})();
