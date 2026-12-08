import { register } from "node:module";
import { fileURLToPath } from "node:url";

/**
 * Lets a test import .ts modules that use the "@/" alias or relative imports without an extension, which Node does not
 * resolve for .ts files: the alias maps to src, and a relative path that is not found is tried again with ".ts".
 */
export function registerTsResolver() {
  const srcRoot = fileURLToPath(new URL("../../", import.meta.url));
  const source = `
import { join } from "node:path";
import { pathToFileURL } from "node:url";
const srcRoot = ${JSON.stringify(srcRoot)};
export async function resolve(specifier, context, nextResolve) {
  if (specifier.startsWith("@/")) {
    return nextResolve(pathToFileURL(join(srcRoot, specifier.slice(2) + (specifier.endsWith(".ts") ? "" : ".ts"))).href, context);
  }
  try {
    return await nextResolve(specifier, context);
  } catch (error) {
    if (error.code === "ERR_MODULE_NOT_FOUND" && specifier.startsWith(".") && !specifier.endsWith(".ts")) {
      return nextResolve(specifier + ".ts", context);
    }
    throw error;
  }
}`;
  register(`data:text/javascript,${encodeURIComponent(source)}`, import.meta.url);
}
