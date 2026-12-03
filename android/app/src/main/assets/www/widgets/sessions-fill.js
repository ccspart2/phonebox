// AI sessions with "Fill the widget" on (sessions-fill.css): the sessions share the widget's space, and a tile tall
// enough for it becomes a card (status, tool and time on top, then the name and its line) instead of a one-line row.

// A tile at least this tall (CSS px) has room for the top line, a name and the line under it.
const TALL = 76;

/** Lays each tile out as a card or a row by its height; does nothing without "Fill the widget". */
export function fitSessionTiles(list) {
  if (!list.classList.contains('s-fill')) return;
  for (const row of list.querySelectorAll(':scope > .sess')) row.classList.toggle('sess-tall', row.clientHeight >= TALL);
}

/** Fits the tiles again whenever the widget changes size. */
export function watchSessionTiles(list) {
  if (!list.classList.contains('s-fill') || typeof ResizeObserver !== 'function') return;
  const watch = new ResizeObserver(() => {
    if (!list.isConnected) { watch.disconnect(); return; } // the widget was taken off the page
    fitSessionTiles(list);
  });
  watch.observe(list);
}
