/**
 * Polls a data-refresh function on two speeds: a slow, indefinite heartbeat (so a page left open
 * eventually notices any change, e.g. another user's action) and a temporary fast burst right
 * after this page's own action — since we know a change is likely imminent (an external worker
 * picking up a job, or handing off to someone else who'll act within seconds) without needing a
 * push channel to tell us exactly when. Call `kick()` after any action that should trigger one.
 */
export class Poller {
  private heartbeatHandle?: ReturnType<typeof setInterval>;
  private burstHandle?: ReturnType<typeof setInterval>;
  private burstTimeoutHandle?: ReturnType<typeof setTimeout>;

  constructor(
    private readonly fn: () => void,
    private readonly options: { heartbeatMs?: number; burstMs?: number; burstDurationMs?: number } = {}
  ) {}

  start(): void {
    const heartbeatMs = this.options.heartbeatMs ?? 8_000;
    this.heartbeatHandle = setInterval(() => this.fn(), heartbeatMs);
    this.kick();
  }

  /** Switch to fast polling for a bounded window — call after an action likely to trigger a change. */
  kick(): void {
    const burstMs = this.options.burstMs ?? 1_000;
    const burstDurationMs = this.options.burstDurationMs ?? 45_000;

    if (this.burstHandle) clearInterval(this.burstHandle);
    if (this.burstTimeoutHandle) clearTimeout(this.burstTimeoutHandle);

    this.burstHandle = setInterval(() => this.fn(), burstMs);
    this.burstTimeoutHandle = setTimeout(() => {
      if (this.burstHandle) clearInterval(this.burstHandle);
      this.burstHandle = undefined;
    }, burstDurationMs);
  }

  stop(): void {
    if (this.heartbeatHandle) clearInterval(this.heartbeatHandle);
    if (this.burstHandle) clearInterval(this.burstHandle);
    if (this.burstTimeoutHandle) clearTimeout(this.burstTimeoutHandle);
  }
}
