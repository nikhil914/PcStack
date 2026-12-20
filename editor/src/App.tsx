import { useEffect, useMemo, useState } from "react";
import {
  GRID_COLS,
  GRID_ROWS,
  type DeskLayout,
  type LayoutWidget,
  type Theme,
  type WidgetType
} from "./protocol";

const PALETTE: { type: WidgetType; title: string; metricIds?: string[]; actionIds?: string[] }[] = [
  { type: "metric.tile", title: "CPU", metricIds: ["cpu.total"] },
  { type: "metric.gauge", title: "RAM", metricIds: ["ram.percent"] },
  { type: "metric.sparkline", title: "GPU", metricIds: ["gpu.load"] },
  { type: "metric.uptime", title: "Uptime", metricIds: ["uptime.seconds"] },
  { type: "metric.gauge", title: "Disk", metricIds: ["disk.percent"] },
  { type: "media.nowPlaying", title: "Media", metricIds: ["media.title", "media.artist", "media.playing"], actionIds: ["media.playPause"] },
  { type: "action.button", title: "Volume", metricIds: ["audio.volume"], actionIds: ["volume.mute"] },
  { type: "mic.mute", title: "Mic", metricIds: ["mic.muted"], actionIds: ["mic.mute"] },
  { type: "display.brightness", title: "Brightness", metricIds: ["display.brightness"], actionIds: ["display.brightnessUp"] },
  { type: "processes.top", title: "Top apps", metricIds: ["processes.cpu"] },
  { type: "clock", title: "Clock" },
  { type: "agent.approval", title: "Agent" }
];

export function App() {
  const [layout, setLayout] = useState<DeskLayout | null>(null);
  const [pageId, setPageId] = useState("home");
  const [theme, setTheme] = useState<Theme>("dark");
  const [status, setStatus] = useState("Loading layout");

  useEffect(() => {
    fetch("/api/v1/layout")
      .then((response) => response.json())
      .then((data: DeskLayout) => {
        setLayout(data);
        setTheme(data.theme);
        setPageId(data.pages[0]?.id ?? "home");
        setStatus("Live");
      })
      .catch(() => setStatus("Agent layout API unavailable"));
  }, []);

  const page = useMemo(
    () => layout?.pages.find((item) => item.id === pageId) ?? layout?.pages[0],
    [layout, pageId]
  );

  async function save(next: DeskLayout) {
    setLayout(next);
    const response = await fetch("/api/v1/layout", {
      method: "PUT",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(next)
    });
    setStatus(response.ok ? "Saved and pushed" : "Save failed");
  }

  function addWidget(entry: (typeof PALETTE)[number]) {
    if (!layout || !page) return;
    const widget: LayoutWidget = {
      id: `${entry.type}-${Date.now()}`,
      type: entry.type,
      title: entry.title,
      frame: firstFreeCell(page.widgets),
      metricIds: entry.metricIds,
      actionIds: entry.actionIds
    };
    const next: DeskLayout = {
      ...layout,
      revision: layout.revision + 1,
      theme,
      pages: layout.pages.map((item) =>
        item.id === page.id ? { ...item, widgets: [...item.widgets, widget] } : item
      )
    };
    void save(next);
  }

  function moveWidget(id: string, dx: number, dy: number) {
    if (!layout || !page) return;
    const next: DeskLayout = {
      ...layout,
      revision: layout.revision + 1,
      pages: layout.pages.map((item) =>
        item.id !== page.id
          ? item
          : {
              ...item,
              widgets: item.widgets.map((widget) =>
                widget.id !== id
                  ? widget
                  : {
                      ...widget,
                      frame: {
                        ...widget.frame,
                        x: clamp(widget.frame.x + dx, 0, GRID_COLS - widget.frame.w),
                        y: clamp(widget.frame.y + dy, 0, GRID_ROWS - widget.frame.h)
                      }
                    }
              )
            }
      )
    };
    void save(next);
  }

  return (
    <main className={`shell theme-${theme}`}>
      <header>
        <p className="eyebrow">DeskPanel</p>
        <h1>Layout editor</h1>
        <p className="lede">{status}. Drag widgets with the arrow controls. Layouts push to connected phones.</p>
        <div className="toolbar">
          <label>
            Theme
            <select
              value={theme}
              onChange={(event) => {
                const nextTheme = event.target.value as Theme;
                setTheme(nextTheme);
                if (layout) void save({ ...layout, theme: nextTheme, revision: layout.revision + 1 });
              }}
            >
              <option value="dark">Dark</option>
              <option value="light">Light</option>
              <option value="auto">Auto</option>
            </select>
          </label>
          <label>
            Page
            <select value={page?.id ?? ""} onChange={(event) => setPageId(event.target.value)}>
              {layout?.pages.map((item) => (
                <option key={item.id} value={item.id}>
                  {item.title}
                </option>
              ))}
            </select>
          </label>
        </div>
      </header>
      <section className="palette">
        {PALETTE.map((entry) => (
          <button key={entry.type} type="button" onClick={() => addWidget(entry)}>
            Add {entry.title}
          </button>
        ))}
      </section>
      <section className="preview" aria-label="Grid preview">
        {Array.from({ length: GRID_COLS * GRID_ROWS }, (_, index) => (
          <div key={index} className="cell" />
        ))}
        {page?.widgets.map((widget) => (
          <article
            key={widget.id}
            className="widget"
            style={{
              gridColumn: `${widget.frame.x + 1} / span ${widget.frame.w}`,
              gridRow: `${widget.frame.y + 1} / span ${widget.frame.h}`
            }}
          >
            <strong>{widget.title ?? widget.type}</strong>
            <div className="nudge">
              <button type="button" onClick={() => moveWidget(widget.id, -1, 0)}>←</button>
              <button type="button" onClick={() => moveWidget(widget.id, 1, 0)}>→</button>
              <button type="button" onClick={() => moveWidget(widget.id, 0, -1)}>↑</button>
              <button type="button" onClick={() => moveWidget(widget.id, 0, 1)}>↓</button>
            </div>
          </article>
        ))}
      </section>
    </main>
  );
}

function clamp(value: number, min: number, max: number) {
  return Math.min(max, Math.max(min, value));
}

function firstFreeCell(widgets: LayoutWidget[]) {
  const occupied = new Set(widgets.flatMap((widget) => cells(widget)));
  for (let y = 0; y < GRID_ROWS; y += 1) {
    for (let x = 0; x < GRID_COLS - 2; x += 1) {
      if (!occupied.has(`${x},${y}`) && !occupied.has(`${x + 1},${y}`) && !occupied.has(`${x + 2},${y}`)) {
        return { x, y, w: 3, h: 1 };
      }
    }
  }
  return { x: 0, y: 0, w: 3, h: 1 };
}

function cells(widget: LayoutWidget) {
  const keys: string[] = [];
  for (let y = widget.frame.y; y < widget.frame.y + widget.frame.h; y += 1) {
    for (let x = widget.frame.x; x < widget.frame.x + widget.frame.w; x += 1) {
      keys.push(`${x},${y}`);
    }
  }
  return keys;
}
