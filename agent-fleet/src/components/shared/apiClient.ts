/**
 * The result of one call to the backend's JSON API. A call never throws: a request that could not be sent, an answer
 * that is not ok, and a body that is not JSON each come back as `{ ok: false }`, and the caller decides what to show.
 * A request that could not be sent has status 0.
 */
export type ApiResult<T> = { ok: true; data: T; status: number } | { ok: false; status: number; error: string };

export type ApiInit = {
  /** Stops the request when it fires. Nothing is attached unless given. */
  signal?: AbortSignal;
  /** Gives up after this many milliseconds. No timeout is applied unless given. */
  timeoutMs?: number;
};

/** GET a JSON resource. Always sends `cache: "no-store"`, as the panels and polls that use it always did. */
export async function getJson<T>(path: string, init: ApiInit = {}): Promise<ApiResult<T>> {
  const signal = signalFor(init);
  let response: Response;
  try {
    response = await fetch(path, signal ? { cache: "no-store", signal } : { cache: "no-store" });
  } catch {
    return { ok: false, status: 0, error: "The request could not be sent." };
  }
  if (!response.ok) return { ok: false, status: response.status, error: `The request failed with status ${response.status}.` };
  try {
    return { ok: true, data: (await response.json()) as T, status: response.status };
  } catch {
    return { ok: false, status: response.status, error: "The response was not valid JSON." };
  }
}

/**
 * GET a path with exactly the request options given, and nothing added. Returns the fetch promise unchanged, so it throws
 * exactly when fetch throws, and an answer that is not ok is still returned for the caller to read. Use it where getJson
 * would change what the caller sees: an error answer whose body is read, text rather than JSON, a call that relies on a
 * throw, or a request that sends no cache option.
 */
export function getResponse(path: string, init?: RequestInit): Promise<Response> {
  return fetch(path, init);
}

/**
 * Sends a POST, PUT, PATCH or DELETE. With a body (anything but undefined) the request carries
 * `content-type: application/json` and the body as JSON; without one neither is sent. Returns the fetch promise
 * unchanged, so it throws exactly when fetch throws. `init` takes the other request options; headers are not among
 * them, because the JSON content type replaces any.
 */
export function sendJson(
  path: string,
  method: "POST" | "PUT" | "PATCH" | "DELETE",
  body?: unknown,
  init: Omit<RequestInit, "method" | "headers" | "body"> = {},
): Promise<Response> {
  if (body === undefined) return fetch(path, { ...init, method });
  return fetch(path, { ...init, method, headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
}

/** The caller's signal and the timeout combined, or whichever one is given, or none. */
function signalFor({ signal, timeoutMs }: ApiInit): AbortSignal | undefined {
  const timer = timeoutMs === undefined ? undefined : AbortSignal.timeout(timeoutMs);
  if (signal && timer) return AbortSignal.any([signal, timer]);
  return signal ?? timer;
}
