import type { ToolsMenuItem } from "@copilotkit/react-core/v2";

/** One entry of the attachment menu: a label and the action it runs when chosen, if it has one. */
export type FlatMenuItem = {
  label: string;
  action?: () => void;
};

/** The tools menu as a flat list of items: groups are opened into their items, separators are dropped. */
export function flattenMenuItems(items: (ToolsMenuItem | "-")[] | undefined): FlatMenuItem[] {
  if (!items) return [];

  const flattened: FlatMenuItem[] = [];
  for (const item of items) {
    if (item === "-") continue;
    if (item.items) {
      flattened.push(...flattenMenuItems(item.items));
    } else {
      flattened.push({ label: item.label, action: item.action });
    }
  }
  return flattened;
}
