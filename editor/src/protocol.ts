export type Theme = "dark" | "light" | "auto";

export type WidgetType =
  | "metric.tile"
  | "metric.gauge"
  | "metric.sparkline"
  | "metric.battery"
  | "metric.uptime"
  | "processes.top"
  | "media.nowPlaying"
  | "mixer.apps"
  | "mic.mute"
  | "display.brightness"
  | "action.button"
  | "agent.approval"
  | "webhook.tile"
  | "clock";

export interface WidgetFrame {
  x: number;
  y: number;
  w: number;
  h: number;
}

export interface LayoutWidget {
  id: string;
  type: WidgetType;
  title?: string;
  frame: WidgetFrame;
  metricIds?: string[];
  actionIds?: string[];
}

export interface LayoutPage {
  id: string;
  title: string;
  grid: { cols: 12; rows: 6 };
  widgets: LayoutWidget[];
}

export interface DeskLayout {
  schemaVersion: 1;
  layoutId: string;
  profileId: string;
  revision: number;
  theme: Theme;
  pages: LayoutPage[];
}

export const GRID_COLS = 12;
export const GRID_ROWS = 6;
