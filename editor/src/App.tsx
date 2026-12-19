import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from "react";
import {
  GRID_COLS,
  GRID_ROWS,
  type DeskLayout,
  type LayoutPage,
  type LayoutWidget,
  type Theme,
  type WidgetFrame,
  type WidgetType
} from "./protocol";
import { MAX_PAGES, WEBHOOK_ID, findFreeFrame, isFree, newId, placeWidget, updateWidget } from "./layoutOps";

type PaletteEntry = { type: WidgetType; title: string; metricIds?: string[]; actionIds?: string[]; size?: { w: number; h: number } };

const PALETTE: PaletteEntry[] = [
  { type: "metric.tile", title: "CPU", metricIds: ["cpu.total"] },
  { type: "metric.gauge", title: "RAM", metricIds: ["ram.percent"] },
  { type: "metric.sparkline", title: "GPU", metricIds: ["gpu.load"], size: { w: 4, h: 2 } },
  { type: "metric.uptime", title: "Uptime", metricIds: ["uptime.seconds"] },
  { type: "metric.gauge", title: "Disk", metricIds: ["disk.percent"] },
  { type: "metric.tile", title: "Download", metricIds: ["net.rx"] },
  { type: "media.nowPlaying", title: "Media", metricIds: ["media.title", "media.artist", "media.playing"], actionIds: ["media.playPause"], size: { w: 4, h: 2 } },
  { type: "action.button", title: "Volume", metricIds: ["audio.volume"], actionIds: ["volume.mute"] },
  { type: "mic.mute", title: "Mic", metricIds: ["mic.muted"], actionIds: ["mic.mute"] },
  { type: "display.brightness", title: "Brightness", metricIds: ["display.brightness"], actionIds: ["display.brightnessUp"], size: { w: 3, h: 2 } },
  { type: "processes.top", title: "Top apps", metricIds: ["processes.cpu"], size: { w: 4, h: 3 } },
  { type: "webhook.tile", title: "Webhook" },
  { type: "clock", title: "Clock" },
  { type: "agent.approval", title: "Agent" }
];

const SAVE_DELAY_MS = 600;

type Drag = { id: string; mode: "move" | "resize"; startX: number; startY: number; origin: WidgetFrame; frame: WidgetFrame };

export function App() {
  const [layout, setLayout] = useState<DeskLayout | null>(null);
  const [pageId, setPageId] = useState<string | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [status, setStatus] = useState("Loading layout");
  const [conflict, setConflict] = useState(false);
  const [drag, setDrag] = useState<Drag | null>(null);
  const savedRevision = useRef(0);
  const saveTimer = useRef<number | undefined>(undefined);
  const gridRef = useRef<HTMLElement | null>(null);

  const load = useCallback(async () => {
    try {
      const response = await fetch("/api/v1/layout");
      if (!response.ok) throw new Error(String(response.status));
      const data = (await response.json()) as DeskLayout;
      savedRevision.current = data.revision;
      setLayout(data);
      setPageId((current) => (data.pages.some((p) => p.id === current) ? current : data.pages[0]?.id ?? null));
      setConflict(false);
      setStatus("Up to date");
    } catch {
      setStatus("Could not reach the DeskPanel agent. Is it running?");
    }
  }, []);

  useEffect(() => {
    void load();
    return () => window.clearTimeout(saveTimer.current);
  }, [load]);

  const save = useCallback(async (next: DeskLayout) => {
    const body = { ...next, revision: savedRevision.current + 1 };
    setStatus("Saving");
    try {
      const response = await fetch("/api/v1/layout", {
        method: "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body)
      });
      if (response.ok) {
        const result = (await response.json().catch(() => ({}))) as { revision?: number };
        savedRevision.current = result.revision ?? body.revision;
        setStatus("Saved and sent to your phones");
      } else if (response.status === 409) {
        setConflict(true);
        setStatus("This layout was changed in another window.");
      } else {
        const result = (await response.json().catch(() => ({}))) as { errors?: string[] };
        setStatus(`Not saved: ${result.errors?.join("; ") ?? `error ${response.status}`}`);
      }
    } catch {
      setStatus("Not saved: the agent did not answer.");
    }
  }, []);

  /** Applies an edit right away and saves it once edits pause. */
  const edit = useCallback(
    (change: (current: DeskLayout) => DeskLayout) => {
      if (conflict) return;
      setLayout((current) => {
        if (!current) return current;
        const next = change(current);
        window.clearTimeout(saveTimer.current);
        saveTimer.current = window.setTimeout(() => void save(next), SAVE_DELAY_MS);
        setStatus("Unsaved changes");
        return next;
      });
    },
    [conflict, save]
  );

  const page = useMemo(() => layout?.pages.find((p) => p.id === pageId) ?? layout?.pages[0], [layout, pageId]);
  const selected = page?.widgets.find((w) => w.id === selectedId) ?? null;

  function editPage(change: (current: LayoutPage) => LayoutPage) {
    if (!page) return;
    edit((current) => ({ ...current, pages: current.pages.map((p) => (p.id === page.id ? change(p) : p)) }));
  }

  function addWidget(entry: PaletteEntry) {
    if (!page) return;
    const spot = findFreeFrame(page, entry.size);
    if (!spot) {
      setStatus("This page is full. Remove or shrink a tile, or add a page.");
      return;
    }
    const id = newId(entry.type, page.widgets.map((w) => w.id));
    const widget: LayoutWidget = {
      id,
      type: entry.type,
      title: entry.title,
      frame: spot,
      ...(entry.metricIds ? { metricIds: entry.metricIds } : {}),
      ...(entry.actionIds ? { actionIds: entry.actionIds } : {}),
      ...(entry.type === "webhook.tile" ? { config: { webhookId: "ci" } } : {})
    };
    editPage((p) => ({ ...p, widgets: [...p.widgets, widget] }));
    setSelectedId(id);
  }

  function removeWidget(id: string) {
    editPage((p) => ({ ...p, widgets: p.widgets.filter((w) => w.id !== id) }));
    setSelectedId(null);
  }

  function tryFrame(widget: LayoutWidget, frame: WidgetFrame) {
    if (!page) return;
    if (!isFree(page, frame, widget.id)) {
      setStatus("That spot is taken or off the grid.");
      return;
    }
    editPage((p) => placeWidget(p, widget.id, frame));
  }

  function onWidgetKey(event: KeyboardEvent, widget: LayoutWidget) {
    const step: Record<string, [number, number]> = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
    if (event.key === "Delete" || event.key === "Backspace") {
      event.preventDefault();
      removeWidget(widget.id);
      return;
    }
    const delta = step[event.key];
    if (!delta) return;
    event.preventDefault();
    const f = widget.frame;
    tryFrame(widget, event.shiftKey ? { ...f, w: f.w + delta[0], h: f.h + delta[1] } : { ...f, x: f.x + delta[0], y: f.y + delta[1] });
  }

  function cellSize() {
    const rect = gridRef.current?.getBoundingClientRect();
    return rect ? { w: rect.width / GRID_COLS, h: rect.height / GRID_ROWS } : { w: 1, h: 1 };
  }

  function startDrag(event: PointerEvent, widget: LayoutWidget, mode: Drag["mode"]) {
    if (event.button !== 0 || conflict) return;
    event.stopPropagation();
    (event.currentTarget as Element).setPointerCapture(event.pointerId);
    setSelectedId(widget.id);
    setDrag({ id: widget.id, mode, startX: event.clientX, startY: event.clientY, origin: widget.frame, frame: widget.frame });
  }

  function moveDrag(event: PointerEvent) {
    if (!drag) return;
    const cell = cellSize();
    const dx = Math.round((event.clientX - drag.startX) / cell.w);
    const dy = Math.round((event.clientY - drag.startY) / cell.h);
    const o = drag.origin;
    const frame = drag.mode === "move"
      ? { ...o, x: Math.min(Math.max(o.x + dx, 0), GRID_COLS - o.w), y: Math.min(Math.max(o.y + dy, 0), GRID_ROWS - o.h) }
      : { ...o, w: Math.min(Math.max(o.w + dx, 1), GRID_COLS - o.x), h: Math.min(Math.max(o.h + dy, 1), GRID_ROWS - o.y) };
    if (frame.x !== drag.frame.x || frame.y !== drag.frame.y || frame.w !== drag.frame.w || frame.h !== drag.frame.h) {
      setDrag({ ...drag, frame });
    }
  }

  function endDrag() {
    if (!drag || !page) return;
    const widget = page.widgets.find((w) => w.id === drag.id);
    const f = drag.frame;
    const o = drag.origin;
    setDrag(null);
    if (widget && (f.x !== o.x || f.y !== o.y || f.w !== o.w || f.h !== o.h)) tryFrame(widget, f);
  }

  function addPage() {
    if (!layout || layout.pages.length >= MAX_PAGES) return;
    const id = newId("page", layout.pages.map((p) => p.id));
    edit((current) => ({
      ...current,
      pages: [...current.pages, { id, title: `Page ${current.pages.length + 1}`, grid: { cols: 12, rows: 6 }, widgets: [] }]
    }));
    setPageId(id);
  }

  function removePage() {
    if (!layout || !page || layout.pages.length <= 1) return;
    if (page.widgets.length > 0 && !window.confirm(`Delete "${page.title}" and its ${page.widgets.length} tiles?`)) return;
    const remaining = layout.pages.filter((p) => p.id !== page.id);
    edit((current) => ({ ...current, pages: current.pages.filter((p) => p.id !== page.id) }));
    setPageId(remaining[0].id);
  }

  const theme: Theme = layout?.theme ?? "dark";
  const dragFrame = drag?.frame;
  const dragOk = drag && page ? isFree(page, drag.frame, drag.id) : true;

  return (
    <main className={`shell theme-${theme}`}>
      <header>
        <p className="eyebrow">DeskPanel</p>
        <h1>Layout editor</h1>
        <p className="lede" role="status" aria-live="polite">
          {status}
          {conflict && (
            <button type="button" className="inline" onClick={() => void load()}>
              Reload the latest layout
            </button>
          )}
        </p>
        <p className="hint">Drag a tile to move it and its corner to resize. With a tile focused, arrow keys move it, Shift + arrows resize it and Delete removes it.</p>
        <div className="toolbar">
          <label>
            Theme
            <select value={theme} disabled={!layout || conflict} onChange={(e) => edit((c) => ({ ...c, theme: e.target.value as Theme }))}>
              <option value="dark">Dark</option>
              <option value="light">Light</option>
              <option value="auto">Follow the phone</option>
            </select>
          </label>
          <label>
            <input
              type="checkbox"
              disabled={!layout || conflict}
              checked={layout?.oled?.pureBlack ?? true}
              onChange={(e) => edit((c) => ({ ...c, oled: { ...c.oled, pureBlack: e.target.checked } }))}
            />
            Pure black (OLED)
          </label>
          <label>
            <input
              type="checkbox"
              disabled={!layout || conflict}
              checked={layout?.oled?.nightClock ?? true}
              onChange={(e) => edit((c) => ({ ...c, oled: { ...c.oled, nightClock: e.target.checked } }))}
            />
            Night clock when idle
          </label>
        </div>
      </header>

      <nav className="pages" role="tablist" aria-label="Pages">
        {layout?.pages.map((p) => (
          <button key={p.id} type="button" role="tab" aria-selected={p.id === page?.id} onClick={() => { setPageId(p.id); setSelectedId(null); }}>
            {p.title}
          </button>
        ))}
        <button type="button" onClick={addPage} disabled={!layout || conflict || layout.pages.length >= MAX_PAGES}>
          + Add page
        </button>
      </nav>

      {page && (
        <div className="toolbar">
          <label>
            Page name
            <input
              value={page.title}
              maxLength={64}
              disabled={conflict}
              onChange={(e) => editPage((p) => ({ ...p, title: e.target.value || " " }))}
            />
          </label>
          <button type="button" onClick={removePage} disabled={conflict || (layout?.pages.length ?? 0) <= 1}>
            Delete page
          </button>
        </div>
      )}

      <section className="palette" aria-label="Add a tile">
        {PALETTE.map((entry) => (
          <button key={`${entry.type}-${entry.title}`} type="button" disabled={!page || conflict} onClick={() => addWidget(entry)}>
            Add {entry.title}
          </button>
        ))}
      </section>

      <div className="workspace">
        <section
          className="preview"
          aria-label={`Grid for ${page?.title ?? "page"}, ${GRID_COLS} columns by ${GRID_ROWS} rows`}
          ref={gridRef}
          onPointerMove={moveDrag}
          onPointerUp={endDrag}
          onPointerCancel={() => setDrag(null)}
          onPointerDown={() => setSelectedId(null)}
        >
          {Array.from({ length: GRID_COLS * GRID_ROWS }, (_, index) => (
            <div key={index} className="cell" aria-hidden="true" />
          ))}
          {page?.widgets.map((widget) => {
            const frame = drag?.id === widget.id && dragFrame ? dragFrame : widget.frame;
            const classes = ["widget", widget.id === selectedId ? "selected" : "", drag?.id === widget.id && !dragOk ? "blocked" : ""].join(" ");
            return (
              <article
                key={widget.id}
                className={classes}
                tabIndex={0}
                aria-label={`${widget.title ?? widget.type}, column ${frame.x + 1}, row ${frame.y + 1}, ${frame.w} wide, ${frame.h} high`}
                style={{ gridColumn: `${frame.x + 1} / span ${frame.w}`, gridRow: `${frame.y + 1} / span ${frame.h}` }}
                onFocus={() => setSelectedId(widget.id)}
                onKeyDown={(e) => onWidgetKey(e, widget)}
                onPointerDown={(e) => startDrag(e, widget, "move")}
              >
                <strong>{widget.title ?? widget.type}</strong>
                <span className="type">{widget.type}</span>
                <span className="resize" aria-hidden="true" onPointerDown={(e) => startDrag(e, widget, "resize")} />
              </article>
            );
          })}
        </section>

        {selected && (
          <aside className="inspector" aria-label="Selected tile">
            <h2>{selected.title ?? selected.type}</h2>
            <label>
              Title
              <input
                value={selected.title ?? ""}
                maxLength={64}
                onChange={(e) => editPage((p) => updateWidget(p, selected.id, (w) => ({ ...w, title: e.target.value })))}
              />
            </label>
            <div className="size">
              <label>
                Width
                <input type="number" min={1} max={GRID_COLS} value={selected.frame.w} onChange={(e) => tryFrame(selected, { ...selected.frame, w: Number(e.target.value) })} />
              </label>
              <label>
                Height
                <input type="number" min={1} max={GRID_ROWS} value={selected.frame.h} onChange={(e) => tryFrame(selected, { ...selected.frame, h: Number(e.target.value) })} />
              </label>
            </div>
            {selected.type === "webhook.tile" && (
              <WebhookField
                value={selected.config?.webhookId ?? ""}
                onChange={(webhookId) => editPage((p) => updateWidget(p, selected.id, (w) => ({ ...w, config: { ...w.config, webhookId } })))}
              />
            )}
            <button type="button" className="danger" onClick={() => removeWidget(selected.id)}>
              Remove tile
            </button>
          </aside>
        )}
      </div>
    </main>
  );
}

function WebhookField({ value, onChange }: { value: string; onChange: (id: string) => void }) {
  const [draft, setDraft] = useState(value);
  useEffect(() => setDraft(value), [value]);
  const valid = WEBHOOK_ID.test(draft);
  return (
    <label>
      Webhook id
      <input
        value={draft}
        maxLength={32}
        aria-invalid={!valid}
        onChange={(e) => {
          const next = e.target.value.toLowerCase();
          setDraft(next);
          if (WEBHOOK_ID.test(next)) onChange(next);
        }}
      />
      <small>{valid ? `POST to /api/v1/webhook/${draft}` : "1 to 32 lowercase letters or digits"}</small>
    </label>
  );
}
