/**
 * For a button that disappears with what it does: when that took the focus with it, the focus goes to the element with this id
 * (which needs a tabIndex), so that a keyboard or screen reader user stays where they were.
 */
export function focusWhenGone(id: string) {
  requestAnimationFrame(() => {
    if (document.activeElement === null || document.activeElement === document.body) document.getElementById(id)?.focus({ preventScroll: true });
  });
}
