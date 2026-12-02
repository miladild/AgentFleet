import { readFile } from "node:fs/promises";
import path from "node:path";

/** Serves the usage guide, a markdown file bundled with the app, as text; it is read from disk on each request. */
export async function GET() {
  const filePath = path.join(process.cwd(), "src", "content", "usage-guide.md");
  const content = await readFile(filePath, "utf-8");
  return new Response(content, {
    headers: { "content-type": "text/markdown; charset=utf-8" },
  });
}
