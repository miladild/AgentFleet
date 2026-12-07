import type { BenchModels } from "@/wire/models";
import { groupRowText } from "./modelsPresentation";

const COLUMNS = ["Machine", "Model", "Runs", "Done and correct", "False accepts", "Parked", "Timed out", "Errors", "Tasks", "Last run"];

/** The counts table: one row per machine and model, with how each of its runs ended. */
export function ModelsCountsTable({ data }: { data: BenchModels }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-left text-xs">
        <caption className="pb-2 text-left text-[11px] text-neutral-500">Counts by machine and model</caption>
        <thead>
          <tr className="border-b border-neutral-700 text-neutral-500">
            {COLUMNS.map((column) => (
              <th key={column} scope="col" className="py-1.5 pr-3 font-normal">
                {column}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {data.groups.map((group) => {
            const row = groupRowText(group);
            return (
              <tr key={`${group.node}|${group.model}`} className="border-b border-neutral-800 align-top text-neutral-200">
                <th scope="row" className="py-1.5 pr-3 font-mono font-normal">
                  {row.machine}
                </th>
                <td className="py-1.5 pr-3 font-mono">{row.model}</td>
                <td className="py-1.5 pr-3">
                  {row.runs}
                  {row.tag && (
                    <span className="ml-2 rounded border border-neutral-600 px-1.5 py-0.5 text-[10px] text-neutral-400">{row.tag}</span>
                  )}
                </td>
                <td className="py-1.5 pr-3">{row.doneAndCorrect}</td>
                <td className="py-1.5 pr-3">{row.falseAccepts}</td>
                <td className="py-1.5 pr-3">{row.parked}</td>
                <td className="py-1.5 pr-3">{row.timedOut}</td>
                <td className="py-1.5 pr-3">{row.errors}</td>
                <td className="py-1.5 pr-3">{row.tasks}</td>
                <td className="whitespace-nowrap py-1.5">{row.lastRun}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
