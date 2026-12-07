import type { McpTestResult as TestResult } from "@/wire/tools";

/** What the test of a server reported: the tools it offers, or why it did not start. */
export function McpTestResult({ test }: { test: TestResult }) {
  if (!test.ok) {
    return (
      <div className="text-xs bg-red-500/10 border border-red-500/30 rounded p-2">
        <p className="text-red-300">It did not start.</p>
        <pre className="mt-1 whitespace-pre-wrap break-words text-red-200 max-h-40 overflow-y-auto">{test.error}</pre>
      </div>
    );
  }
  return (
    <div className="text-xs bg-emerald-500/10 border border-emerald-500/30 rounded p-2">
      <p className="text-emerald-300">Works: it started and offers {test.tools.length} tools.</p>
      <ul className="mt-1 space-y-0.5 max-h-40 overflow-y-auto">
        {test.tools.map((t) => (
          <li key={t.name} className="text-neutral-400">
            <span className="font-mono text-neutral-200">{t.name}</span>
            {t.readOnly && <span className="text-[10px] text-sky-300"> read-only</span>} {t.description.slice(0, 120)}
          </li>
        ))}
      </ul>
    </div>
  );
}
