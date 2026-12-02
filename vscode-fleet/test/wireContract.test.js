// Run with: npm test (compiles first). Fails when the extension's copies of the shared backend records drift from the web
// wire module: a field the web record lacks, or one typed or optional differently. A subset of the fields is allowed.
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const extensionWire = path.join(__dirname, "..", "src", "wire.ts");
const webWire = path.join(__dirname, "..", "..", "agent-fleet", "src", "wire");

function readText(file) {
  return fs.readFileSync(file, "utf8");
}

// The fields of one "export type NAME = { ... };" record: name -> { optional, type }. Comment lines are skipped.
function recordFields(source, name, file) {
  const start = source.search(new RegExp(`export type ${name} = \\{`));
  assert.notEqual(start, -1, `${name} is not declared in ${file}`);
  const body = source.slice(source.indexOf("{", start) + 1, source.indexOf("\n};", start));
  const fields = new Map();
  for (const line of body.split("\n")) {
    const match = /^\s+(\w+)(\?)?:\s*(.+?);\s*$/.exec(line);
    if (match) fields.set(match[1], { optional: match[2] === "?", type: match[3].replace(/\s+/g, " ").trim() });
  }
  return fields;
}

const pairs = [
  { ours: "PlanSummaryWire", file: "plan.ts", theirs: "PlanSummary" },
  { ours: "SessionSummary", file: "session.ts", theirs: "SessionSummary" },
  { ours: "PendingApproval", file: "approval.ts", theirs: "PendingApproval" },
];

for (const { ours, file, theirs } of pairs) {
  test(`${ours} in src/wire.ts matches the web ${theirs} for every field it has`, () => {
    const mine = recordFields(readText(extensionWire), ours, "src/wire.ts");
    const web = recordFields(readText(path.join(webWire, file)), theirs, `agent-fleet/src/wire/${file}`);
    assert.ok(mine.size > 0, `${ours} has no fields`);
    for (const [field, spec] of mine) {
      assert.ok(web.has(field), `${ours}.${field} is not a field of the web ${theirs}`);
      assert.deepEqual(spec, web.get(field), `${ours}.${field} is typed or optional differently from the web ${theirs}`);
    }
  });
}
