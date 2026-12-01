/** What the counts mean, shown above the table. */
export function ModelsIntro() {
  return (
    <div className="space-y-2 text-xs text-neutral-500">
      <p>
        These are counts of the task runs you imported from benchmark runs, by machine and model: how many runs each machine and model
        did, and how each one ended. They are not a recommendation. Nothing here ranks models, and run times are not shown.
      </p>
      <p>
        Done and correct: the plan finished and its hidden tests passed. A false accept is a plan that said done while its hidden tests
        failed; it is counted on its own and never as done and correct. Parked, timed out and errors count the runs in which a step was
        parked, the run timed out, or an error was recorded. A machine and model with fewer than five runs is marked too few to judge.
      </p>
    </div>
  );
}

/** Shown in place of the counts table when no batch has been imported yet. */
export function NoImportsNote() {
  return (
    <div className="space-y-2 rounded-md border border-neutral-700 p-3 text-xs text-neutral-400">
      <p className="text-neutral-200">No benchmark runs imported yet.</p>
      <p>
        To add some, run a batch as bench/README.md describes, or try one candidate model on one worker with
        scripts/Test-CandidateModel.ps1, then import its results.jsonl below, with its run.json if you have it.
        To see which models each machine has installed, run scripts/Get-FleetModels.ps1 on the hub.
      </p>
    </div>
  );
}
