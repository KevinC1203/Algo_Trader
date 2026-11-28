import { useEffect, useRef } from "react";
import { createChart, darkTheme, lightTheme, type Chart, type SeriesApi, type SeriesMarker, type SeriesMarkers } from "openalgo-charts";
import type { BarDto, MarkerDto } from "./types";

export type ChartThemeName = "dark" | "light";

interface ChartPaneProps {
  bars: BarDto[];
  markers: MarkerDto[];
  theme: ChartThemeName;
}

export function ChartPane({ bars, markers, theme }: ChartPaneProps) {
  const hostRef = useRef<HTMLDivElement>(null);
  const chartRef = useRef<Chart | null>(null);
  const seriesRef = useRef<SeriesApi | null>(null);
  const markersRef = useRef<SeriesMarkers | null>(null);
  const palette = theme === "light" ? lightTheme : darkTheme;

  useEffect(() => {
    const host = hostRef.current;
    if (!host) {
      return;
    }

    const chart = createChart(host, { theme: palette });
    const series = chart.addSeries("candlestick");
    chartRef.current = chart;
    seriesRef.current = series;
    markersRef.current = series.createMarkers();
    return () => {
      chart.destroy();
      chartRef.current = null;
      seriesRef.current = null;
      markersRef.current = null;
    };
  }, [palette]);

  useEffect(() => {
    const series = seriesRef.current;
    const chart = chartRef.current;
    const layer = markersRef.current;
    if (!series || !chart || !layer) {
      return;
    }

    const data = bars.map((bar) => ({
      time: bar.time,
      open: bar.open,
      high: bar.high,
      low: bar.low,
      close: bar.close,
      volume: bar.volume,
    }));
    series.setData(data);
    layer.setMarkers(markers.map((marker) => toMarker(marker, palette.upColor, palette.downColor)));
    if (data.length > 0) {
      chart.fitContent();
    }
  }, [bars, markers, palette]);

  return <div ref={hostRef} className="chart-host" />;
}

function toMarker(marker: MarkerDto, upColor: string, downColor: string): SeriesMarker {
  const entry = marker.kind === "entry";
  const upward = entry ? marker.side === "long" : marker.side === "short";
  return {
    time: marker.time,
    position: upward ? "belowBar" : "aboveBar",
    shape: upward ? "arrowUp" : "arrowDown",
    size: "medium",
    color: upward ? upColor : downColor,
    text: marker.name,
  };
}
