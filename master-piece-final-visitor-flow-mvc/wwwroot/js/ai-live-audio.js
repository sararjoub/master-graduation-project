class SkillsSwapPcmCapture extends AudioWorkletProcessor {
    constructor() {
        super();
        this.ratio = sampleRate / 16000;
        this.weight = 0;
        this.sum = 0;
        this.resetFrame();
    }

    resetFrame() {
        this.buffer = new ArrayBuffer(1280);
        this.view = new DataView(this.buffer);
        this.offset = 0;
    }

    process(inputs) {
        const samples = inputs[0]?.[0];
        if (!samples) return true;
        let squareSum = 0;

        for (const sample of samples) {
            squareSum += sample * sample;
            let remaining = 1;
            while (remaining > 1e-9) {
                const weight = Math.min(remaining, this.ratio - this.weight);
                this.sum += sample * weight;
                this.weight += weight;
                remaining -= weight;
                if (this.weight + 1e-9 >= this.ratio) {
                    const normalized = Math.max(-1, Math.min(1, this.sum / this.ratio));
                    this.view.setInt16(this.offset, normalized * (normalized < 0 ? 32768 : 32767), true);
                    this.offset += 2;
                    this.sum = 0;
                    this.weight = 0;
                    if (this.offset === this.buffer.byteLength) {
                        const level = Math.sqrt(squareSum / samples.length);
                        this.port.postMessage({ pcm: this.buffer, level }, [this.buffer]);
                        this.resetFrame();
                    }
                }
            }
        }
        return true;
    }
}

registerProcessor('skills-swap-pcm', SkillsSwapPcmCapture);
