"use client";

import { useEffect, useState } from "react";

/** Whether the browser tab is hidden, so the live pages can pause their motion. */
export function useDocumentHidden() {
  const [hidden, setHidden] = useState(false);
  useEffect(() => {
    const onVisibility = () => setHidden(document.hidden);
    document.addEventListener("visibilitychange", onVisibility);
    return () => document.removeEventListener("visibilitychange", onVisibility);
  }, []);
  return hidden;
}
