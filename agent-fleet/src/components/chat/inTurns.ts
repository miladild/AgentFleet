/** Waits for a timer, so the browser can handle input and paint before the work goes on. */
const nextTask = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

/**
 * The same loader, but each caller waiting for its result is woken in a task of its own. Callers of one shared promise
 * would otherwise all run back to back, as one long block of work.
 */
export function inTurns<Options, Result>(load: (options: Options) => Promise<Result>, turn: () => Promise<void> = nextTask) {
  return (options: Options): Promise<Result> => {
    const loaded = load(options);
    const waiter = {
      then: <Done = Result, Failed = never>(
        done?: ((result: Result) => Done | PromiseLike<Done>) | null,
        failed?: ((reason: unknown) => Failed | PromiseLike<Failed>) | null,
      ) =>
        loaded
          .then(async (result) => {
            await turn();
            return result;
          })
          .then(done, failed),
    };
    // Only `then` is offered: that is what the code highlighter's caller keeps and uses.
    return waiter as Promise<Result>;
  };
}
