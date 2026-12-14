(() => {
  if (window.karaokePcm) return;
  const blockFrames = 2048, sampleRate = 48000;
  const littleEndian = new Uint8Array(new Uint16Array([1]).buffer)[0] === 1;
  let active = false, token = '', moduleAddress = '', timer, generation = 0, streamSerial = 0;
  let current = null, attaching = false, closing = Promise.resolve(), retryMuted = new WeakMap(), retryAfter = new WeakMap();
  class Cancelled extends Error {}
  function failure(code, message) { const error = new Error(message); error.karaokeCode = code; return error; }
  const send = message => window.chrome.webview.postMessage({ karaokePcm: token, ...message });
  const owns = record => active && !record.cancelled && current === record && generation === record.generation;
  const streamTag = () => {
    const random = new Uint32Array(2); crypto.getRandomValues(random);
    return 'pcm-' + Date.now().toString(36) + '-' + (++streamSerial).toString(36) + '-' + Array.from(random, value => value.toString(16)).join('');
  };

  function release(record) {
    if (!record) return Promise.resolve();
    if (record.closed) return record.closed;
    record.cancelled = true;
    record.cancel();
    for (const [target, name, handler] of record.listeners) target.removeEventListener(name, handler);
    record.listeners.length = 0;
    if (record.node) {
      record.node.port.onmessage = null;
      record.node.onprocessorerror = null;
      try { record.node.port.close(); } catch (_) {}
      try { record.node.disconnect(); } catch (_) {}
    }
    if (record.source) try { record.source.disconnect(); } catch (_) {}
    if (record.stream) for (const track of record.stream.getTracks()) try { track.stop(); } catch (_) {}
    if (record.muted) try { record.element.muted = record.oldMuted; } catch (_) {}
    try { record.closed = record.context ? Promise.resolve(record.context.close()).catch(() => {}) : Promise.resolve(); }
    catch (_) { record.closed = Promise.resolve(); }
    return record.closed;
  }
  function queueClose(record) {
    const done = release(record);
    closing = Promise.all([closing, done]).then(() => {});
    return closing;
  }
  function wait(record, operation) {
    return Promise.race([operation, record.cancellation.then(() => { throw new Cancelled(); })]);
  }
  function fail(record, error) {
    if (!owns(record)) return;
    active = false; generation++; clearInterval(timer);
    current = null; queueClose(record);
    send({ code:error?.karaokeCode || 'capture', error:String(error?.message || error) });
  }
  function beginStream(record, reset) {
    if (!owns(record)) return;
    record.epoch = streamTag();
    if (reset) record.node.port.postMessage({ type:'reset', stream:record.epoch });
    send({ state:'stream', stream:record.epoch, sampleRate, transport:'worklet' });
  }
  function base64(buffer) {
    const bytes = new Uint8Array(buffer);
    if (!littleEndian) {
      for (let i = 0; i < bytes.length; i += 4) {
        const a = bytes[i], b = bytes[i + 1];
        bytes[i] = bytes[i + 3]; bytes[i + 1] = bytes[i + 2]; bytes[i + 2] = b; bytes[i + 3] = a;
      }
    }
    let binary = '';
    for (let i = 0; i < bytes.length; i += 16384) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 16384));
    return btoa(binary);
  }
  function listen(record, name, handler, target = record.element) {
    if (typeof target.addEventListener !== 'function') return;
    record.listeners.push([target, name, handler]); target.addEventListener(name, handler);
  }
  function identity(element) {
    return { src:element.src || '', currentSrc:element.currentSrc || '', srcObject:element.srcObject || null };
  }
  function changed(record) {
    const element = record.element, resource = identity(element);
    if (element.isConnected === false || element.readyState < 2 || resource.src !== record.resource.src || resource.currentSrc !== record.resource.currentSrc || resource.srcObject !== record.resource.srcObject) return true;
    if (!record.stream || !record.audioTracks) return false;
    const tracks = record.stream.getAudioTracks();
    return record.stream.active === false || tracks.length !== record.audioTracks.length || tracks.some(track => track.readyState === 'ended' || !record.audioTracks.includes(track));
  }
  function invalidate(record, delay = 0) {
    if (!owns(record)) return;
    retryMuted.set(record.element, record.oldMuted);
    if (delay) retryAfter.set(record.element, Date.now() + delay);
    // Drop the native backlog immediately, even if the replacement is still loading.
    send({ state:'stream', stream:streamTag(), sampleRate, transport:'worklet' });
    generation++; current = null; queueClose(record);
    queueMicrotask(check);
  }
  async function attach(candidate) {
    attaching = true;
    const attempt = ++generation;
    const previous = current; current = null;
    await queueClose(previous);
    let record;
    try {
      if (!active || generation !== attempt) return;
      const oldMuted = retryMuted.has(candidate) ? retryMuted.get(candidate) : candidate.muted;
      retryMuted.delete(candidate);
      record = { element:candidate, generation:attempt, cancelled:false, listeners:[], oldMuted, muted:false, resource:identity(candidate), moduleUrl:moduleAddress };
      record.cancellation = new Promise(resolve => { record.cancel = resolve; });
      current = record;
      listen(record, 'loadstart', () => invalidate(record));
      listen(record, 'emptied', () => invalidate(record));
      const suppress = () => { if (owns(record) && record.muted && !candidate.muted) candidate.muted = true; };
      listen(record, 'volumechange', suppress);
      if (typeof candidate.captureStream !== 'function') throw failure('capture', '此網頁不提供音訊擷取');
      record.stream = candidate.captureStream();
      record.audioTracks = [...record.stream.getAudioTracks()];
      if (!record.audioTracks.length || record.audioTracks.some(track => track.readyState === 'ended') || candidate.readyState < 2 || candidate.isConnected === false) { current = null; await queueClose(record); return; }
      // captureStream queues initial addtrack notifications even when getAudioTracks
      // already contains those tracks. Rebind only when the live membership changed.
      const tracksChanged = () => { if (owns(record) && changed(record)) invalidate(record); };
      listen(record, 'addtrack', tracksChanged, record.stream);
      listen(record, 'removetrack', tracksChanged, record.stream);
      for (const track of record.audioTracks) listen(record, 'ended', () => invalidate(record), track);
      if (typeof AudioContext !== 'function') throw failure('worklet_unavailable', '此網頁無法使用 AudioWorklet 音訊擷取。');
      record.context = new AudioContext({ sampleRate });
      if (record.context.sampleRate !== sampleRate) throw failure('sample_rate', '此裝置無法提供 48000 Hz 網頁音訊擷取。');
      if (!record.context.audioWorklet || typeof AudioWorkletNode !== 'function') throw failure('worklet_unavailable', '此網頁無法使用 AudioWorklet 音訊擷取。');
      if (typeof record.moduleUrl !== 'string' || !record.moduleUrl) throw failure('module_load', 'AudioWorklet 模組位址尚未設定。');
      try { await wait(record, record.context.audioWorklet.addModule(record.moduleUrl, { credentials:'omit' })); }
      catch (error) {
        if (error instanceof Cancelled) throw error;
        throw failure('module_load', 'AudioWorklet 模組載入失敗，請重新開啟播放器後再試。');
      }
      if (!owns(record)) throw new Cancelled();
      record.epoch = streamTag();
      record.node = new AudioWorkletNode(record.context, 'karaoke-capture-2048', {
        numberOfInputs:1, numberOfOutputs:1, outputChannelCount:[2], channelCount:2, channelCountMode:'explicit',
        processorOptions:{ stream:record.epoch, paused:candidate.paused }
      });
      record.node.port.onmessage = event => {
        if (!owns(record)) return;
        if (changed(record)) { invalidate(record); return; }
        const block = event.data;
        if (!block || block.type !== 'block' || block.stream !== record.epoch) return;
        if (!Number.isSafeInteger(block.frame) || block.frame < 0 || !(block.buffer instanceof ArrayBuffer) || block.buffer.byteLength !== blockFrames * 2 * 4) {
          fail(record, failure('processor', '網頁音訊擷取資料不完整，已停止相容模式。')); return;
        }
        try { send({ stream:record.epoch, frame:block.frame, sampleRate, pcm:base64(block.buffer), encoding:'f32le' }); }
        catch (error) { fail(record, error); }
      };
      record.node.onprocessorerror = () => fail(record, failure('processor', 'AudioWorklet 音訊處理中斷，請停止混音後重新啟動相容模式。'));
      const paused = () => { if (owns(record)) record.node.port.postMessage({ type:'paused', value:candidate.paused }); };
      const seek = () => { beginStream(record, true); paused(); };
      listen(record, 'play', paused); listen(record, 'pause', paused); listen(record, 'ended', paused);
      listen(record, 'seeking', seek); listen(record, 'seeked', seek);
      record.muted = true; candidate.muted = true;
      record.source = record.context.createMediaStreamSource(record.stream);
      // Announce before connecting: native clears the previous epoch before any new blocks arrive.
      send({ state:'stream', stream:record.epoch, sampleRate, transport:'worklet' });
      record.source.connect(record.node); record.node.connect(record.context.destination);
      await wait(record, record.context.resume());
      if (!owns(record)) throw new Cancelled();
      if (record.context.state !== 'running') throw Error('請先點選影片播放，再開始混音');
      send({ state:'capturing' });
    } catch (error) {
      if (record && owns(record) && !(error instanceof Cancelled)) {
        if (changed(record)) invalidate(record);
        else if (error.name === 'InvalidStateError' || error.name === 'AbortError') invalidate(record, 250);
        else fail(record, error);
      }
      else if (record) await queueClose(record);
    } finally {
      attaching = false;
      if (active && generation !== attempt) queueMicrotask(check);
    }
  }
  function check() {
    if (!active) return;
    if (current && changed(current)) invalidate(current);
    if (attaching) return;
    const candidate = [...document.querySelectorAll('video,audio')].find(media => media.isConnected !== false && !media.paused && media.readyState >= 2 && Date.now() >= (retryAfter.get(media) || 0));
    if (!candidate || candidate === current?.element) return;
    void attach(candidate);
  }
  function stop() {
    generation++; active = false; clearInterval(timer);
    retryMuted = new WeakMap();
    retryAfter = new WeakMap();
    const previous = current; current = null; queueClose(previous);
  }
  window.karaokePcm = {
    start(id, moduleUrl) { stop(); token = id; moduleAddress = moduleUrl; active = true; timer = setInterval(check, 250); check(); },
    stop
  };
  window.addEventListener('pagehide', stop);
})();
