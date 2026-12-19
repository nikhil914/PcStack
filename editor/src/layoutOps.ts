import { GRID_COLS, GRID_ROWS, type LayoutPage, type LayoutWidget, type WidgetFrame } from "./protocol";

export const MAX_PAGES = 24;

export function fits(frame: WidgetFrame) {
  return frame.x >= 0 && frame.y >= 0 && frame.w >= 1 && frame.h >= 1 &&
    frame.x + frame.w <= GRID_COLS && frame.y + frame.h <= GRID_ROWS;
}

function overlaps(a: WidgetFrame, b: WidgetFrame) {
  return a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h;
}

/** True when the frame is on the grid and clear of every other widget on the page. */
export function isFree(page: LayoutPage, frame: WidgetFrame, ignoreId?: string) {
  return fits(frame) && page.widgets.every((widget) => widget.id === ignoreId || !overlaps(widget.frame, frame));
}

/** First free spot for a new widget, trying the preferred size and then smaller ones. */
export function findFreeFrame(page: LayoutPage, preferred = { w: 3, h: 1 }): WidgetFrame | null {
  const sizes = [preferred, { w: 2, h: 1 }, { w: 1, h: 1 }];
  for (const size of sizes) {
    for (let y = 0; y + size.h <= GRID_ROWS; y += 1) {
      for (let x = 0; x + size.w <= GRID_COLS; x += 1) {
        const frame = { x, y, ...size };
        if (isFree(page, frame)) return frame;
      }
    }
  }
  return null;
}

export function updateWidget(page: LayoutPage, id: string, change: (widget: LayoutWidget) => LayoutWidget): LayoutPage {
  return { ...page, widgets: page.widgets.map((widget) => (widget.id === id ? change(widget) : widget)) };
}

/** Moves or resizes a widget when the new frame is free; otherwise leaves the page as it was. */
export function placeWidget(page: LayoutPage, id: string, frame: WidgetFrame): LayoutPage {
  return isFree(page, frame, id) ? updateWidget(page, id, (widget) => ({ ...widget, frame })) : page;
}

export function newId(prefix: string, taken: Iterable<string>) {
  const used = new Set(taken);
  const base = prefix.replace(/[^A-Za-z0-9._:-]/g, "-").slice(0, 100) || "item";
  for (let n = 1; ; n += 1) {
    const id = `${base}-${n}`;
    if (!used.has(id)) return id;
  }
}

export const WEBHOOK_ID = /^[a-z0-9]{1,32}$/;
