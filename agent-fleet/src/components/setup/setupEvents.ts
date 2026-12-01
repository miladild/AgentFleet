/** Opens the Config panel on a tab from anywhere on the page. */
export function openConfig(tab = "setup") {
  window.dispatchEvent(new CustomEvent("fleet:open-config", { detail: { tab } }));
}

/** Tells listeners (the first-run banner, the node list) that the fleet changed and they should look again. */
export function announceFleetChanged() {
  window.dispatchEvent(new Event("fleet:changed"));
}
