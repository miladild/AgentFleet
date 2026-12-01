const OLLAMA_DEFAULT_PORT = "11434";

function withScheme(value: string): string {
  return /^https?:\/\//i.test(value) ? value : `http://${value}`;
}

function portOf(url: URL): string {
  return url.port || (url.protocol === "http:" ? OLLAMA_DEFAULT_PORT : "443");
}

/** Whether two machine addresses name the same host and port, with or without a scheme. */
export function sameMachine(a: string, b: string): boolean {
  try {
    const left = new URL(withScheme(a));
    const right = new URL(withScheme(b));
    return left.hostname.toLowerCase() === right.hostname.toLowerCase() && portOf(left) === portOf(right);
  } catch {
    return false;
  }
}
