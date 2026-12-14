class KaraokeCapture extends AudioWorkletProcessor {
  constructor(options) {
    super();
    this.stream = options.processorOptions.stream;
    this.paused = options.processorOptions.paused;
    this.buffer = new Float32Array(4096);
    this.used = 0;
    this.frame = 0;
    this.port.onmessage = event => {
      const message = event.data;
      if (message && message.type === 'reset') {
        this.stream = message.stream;
        this.buffer = new Float32Array(4096);
        this.used = 0;
        this.frame = 0;
      } else if (message && message.type === 'paused') this.paused = !!message.value;
    };
  }
  process(inputs, outputs) {
    const output = outputs[0] || [];
    for (const channel of output) channel.fill(0);
    const count = output.length ? output[0].length : 128;
    const input = inputs[0] || [];
    const left = input[0], right = input[1] || left;
    for (let i = 0; i < count; i++) {
      const l = !this.paused && left && i < left.length ? left[i] : 0;
      const r = !this.paused && right && i < right.length ? right[i] : 0;
      this.buffer[this.used * 2] = Number.isFinite(l) ? l : 0;
      this.buffer[this.used * 2 + 1] = Number.isFinite(r) ? r : 0;
      if (++this.used === 2048) {
        this.port.postMessage({ type:'block', stream:this.stream, frame:this.frame, buffer:this.buffer.buffer }, [this.buffer.buffer]);
        this.frame += 2048;
        this.buffer = new Float32Array(4096);
        this.used = 0;
      }
    }
    return true;
  }
}
registerProcessor('karaoke-capture-2048', KaraokeCapture);
