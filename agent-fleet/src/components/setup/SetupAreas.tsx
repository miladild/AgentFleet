import { CheckRow } from "./SetupCheckRow";
import type { SetupReport } from "@/wire/setup";
import { AREAS } from "./setupModel";

/** The summary line of the checklist and the button that runs the checks again. */
export function SetupHeader({
  problems,
  failing,
  firstRun,
  loading,
  onCheckAgain,
}: {
  problems: number;
  failing: boolean;
  firstRun: boolean;
  loading: boolean;
  onCheckAgain: () => void;
}) {
  return (
    <div className="flex items-center gap-3">
      <div className="flex-1">
        <p className={`text-sm font-medium ${failing ? "text-amber-200" : "text-emerald-300"}`}>
          {problems === 0 ? "Everything is set up." : `${problems} ${problems === 1 ? "thing needs" : "things need"} attention.`}
        </p>
        {firstRun && <p className="text-xs text-neutral-400">Welcome. This is a new fleet: work down the list, most items have a button that does it for you.</p>}
      </div>
      <button
        type="button"
        onClick={onCheckAgain}
        disabled={loading}
        className="text-xs px-3 py-1.5 rounded-md bg-neutral-700 text-neutral-100 hover:bg-neutral-600 disabled:opacity-50"
      >
        {loading ? "Checking..." : "Check again"}
      </button>
    </div>
  );
}

/** One area of the checklist, with the page's own warning about the network when it is opened from another computer. */
export function SetupArea({
  area,
  checks,
  viewedRemotely,
  onChanged,
  onOpenTab,
}: {
  area: (typeof AREAS)[number];
  checks: SetupReport["checks"];
  viewedRemotely: boolean;
  onChanged: () => void;
  onOpenTab: (tab: string) => void;
}) {
  const showRemote = area.key === "network" && viewedRemotely;
  return (
    <div>
      <h3 className="text-xs uppercase tracking-wide text-neutral-500">{area.title}</h3>
      <div className="divide-y divide-neutral-800">
        {checks.map((check) => (
          <CheckRow key={check.id} check={check} onChanged={onChanged} onOpenTab={onOpenTab} />
        ))}
        {showRemote && <RemoteWebCheck onChanged={onChanged} onOpenTab={onOpenTab} />}
      </div>
    </div>
  );
}

function RemoteWebCheck({ onChanged, onOpenTab }: { onChanged: () => void; onOpenTab: (tab: string) => void }) {
  return (
    <CheckRow
      check={{
        id: "web-remote",
        area: "network",
        status: "warn",
        title: "This page was opened from another computer",
        detail: `The web UI answers on the network at ${window.location.host}. There is no login, so anyone who can open this page can use the fleet, including its file and command tools.`,
        fix: "Only keep it this way on a network you trust. Without -WebOnLan (or FLEET_WEB_HOST) the web UI answers this computer only.",
      }}
      onChanged={onChanged}
      onOpenTab={onOpenTab}
    />
  );
}
