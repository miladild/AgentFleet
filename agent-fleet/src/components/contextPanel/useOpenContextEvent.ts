import { useEffect } from "react";
import type { Inspection } from "./contextModel";

type OpenContextOptions = {
  setViewing: (id: string) => void;
  setData: (data: Inspection | null) => void;
  setOpen: (open: boolean) => void;
};

/**
 * A plan can open its own context here (the Plans panel dispatches this event), so a run left going overnight can be
 * inspected in the morning without finding the chat it started in.
 */
export function useOpenContextEvent({ setViewing, setData, setOpen }: OpenContextOptions) {
  useEffect(() => {
    const onOpen = (event: Event) => {
      const id = (event as CustomEvent<string>).detail;
      if (typeof id === "string" && id) {
        setViewing(id);
        setData(null);
        setOpen(true);
      }
    };
    window.addEventListener("fleet:open-context", onOpen);
    return () => window.removeEventListener("fleet:open-context", onOpen);
  }, [setViewing, setData, setOpen]);
}
