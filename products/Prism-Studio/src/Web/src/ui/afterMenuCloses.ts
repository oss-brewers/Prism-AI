// Runs a menu's action once the menu has closed. While a menu is open, Fluent's focus manager hides everything outside it from assistive
// technology; a dialog the action opens at once is made inside that hold and stays hidden from screen readers after the menu closes. A module
// of its own, so that what needs only this does not import Fluent's menu.
export function afterMenuCloses(action: () => void): () => void {
  return () => { setTimeout(action, 0); };
}
