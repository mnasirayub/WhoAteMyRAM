const APPEAR = 60000, GONE = 8000;

/** Decides when the engine has nobody left to work for. */
export class Idle {
  constructor(now) { this.expect(now); }
  /** A window was just opened: give it time to appear. */
  expect(now) { this.until = now + APPEAR; }
  done(now, viewers, background) {
    if (viewers || background) this.until = now;
    return now - this.until > GONE;
  }
}
