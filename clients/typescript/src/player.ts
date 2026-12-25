export type PlayerState = 'connecting' | 'playing' | 'waiting' | 'stopped';

/** Plays a camera in a video element over WebRTC. Pass `mount.streams.webRtc`. It connects again by itself when it is lost. */
export class VideoPlayer {
  private peer?: RTCPeerConnection;
  private session?: string;
  private timer?: ReturnType<typeof setTimeout>;
  private wait = 500;
  private stopped = false;

  constructor(
    private readonly video: HTMLVideoElement,
    private readonly address: string,
    /** Told about every change. When the state is 'waiting', the text says why. */
    private readonly onState: (state: PlayerState, reason?: string) => void = () => {},
  ) {
    void this.connect();
  }

  stop() {
    this.stopped = true;
    clearTimeout(this.timer);
    this.release();
    this.video.srcObject = null;
    this.onState('stopped');
  }

  private async connect() {
    this.onState('connecting');
    const peer = this.peer = new RTCPeerConnection();
    const current = () => this.peer === peer && !this.stopped;
    try {
      const receiver = peer.addTransceiver('video', { direction: 'recvonly' }).receiver;
      // Live picture first: do not hold frames back to make the motion smoother.
      if ('jitterBufferTarget' in receiver) receiver.jitterBufferTarget = 0;
      peer.ontrack = e => {
        this.video.srcObject = new MediaStream([e.track]);
        this.video.play().catch(() => { /* the page's own controls can start it */ });
      };
      peer.onconnectionstatechange = () => {
        if (!current()) return;
        if (peer.connectionState === 'connected') {
          this.wait = 500;
          this.onState('playing');
        } else if (peer.connectionState === 'failed' || peer.connectionState === 'closed') this.retry('The video connection was lost.');
      };
      await peer.setLocalDescription();
      const response = await fetch(this.address, { method: 'POST', headers: { 'content-type': 'application/sdp' }, body: peer.localDescription!.sdp });
      const answer = await response.text();
      const session = response.headers.get('location');
      if (!current()) {
        if (session) void fetch(new URL(session, this.address), { method: 'DELETE' }).catch(() => {});
        return;
      }
      if (!response.ok) return this.retry(answer || response.statusText);
      if (session) this.session = new URL(session, this.address).href;
      await peer.setRemoteDescription({ type: 'answer', sdp: answer });
    } catch (e) {
      if (current()) this.retry(e instanceof Error ? e.message : String(e));
    }
  }

  private retry(reason: string) {
    this.release();
    this.onState('waiting', reason);
    this.timer = setTimeout(() => void this.connect(), this.wait);
    this.wait = Math.min(this.wait * 2, 10000);
  }

  private release() {
    const peer = this.peer;
    this.peer = undefined;
    peer?.close();
    if (this.session) void fetch(this.session, { method: 'DELETE', keepalive: true }).catch(() => {});
    this.session = undefined;
  }
}
