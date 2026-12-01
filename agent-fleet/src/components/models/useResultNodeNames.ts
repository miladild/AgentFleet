"use client";

import { useEffect, useState } from "react";
import { importFileProblem, nodeNamesFromResults } from "./modelsPresentation";

/** The machines named in the results file decide which model boxes the form shows. Read once per chosen file. */
export function useResultNodeNames(resultsFile: File | null): string[] {
  const [nodeNames, setNodeNames] = useState<string[]>([]);

  useEffect(() => {
    let current = true;
    if (!resultsFile || importFileProblem(resultsFile)) {
      setNodeNames([]);
      return;
    }
    resultsFile
      .text()
      .then((text) => {
        if (current) setNodeNames(nodeNamesFromResults(text));
      })
      .catch(() => {
        if (current) setNodeNames([]);
      });
    return () => {
      current = false;
    };
  }, [resultsFile]);

  return nodeNames;
}
