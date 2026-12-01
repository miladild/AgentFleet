/** What a live page shows until its first data arrives, or the error that stopped it. */
export function LiveEmpty({ error }: { error: string | null }) {
  return (
    <div className="live-root">
      <div className="live-empty" style={{ gridRow: "1 / -1" }}>
        <span className="live-glow-text">{error ?? "connecting to the fleet…"}</span>
      </div>
    </div>
  );
}
