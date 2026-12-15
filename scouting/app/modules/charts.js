import { DEFAULT_AXES, METHOD_LABELS, PROGRESSION_AXES, RADAR_MAX_AXES, SCATTER_PRESETS, collator } from "./constants.js";
import { activeDataset, els, state } from "./state.js";
import { readScalarFilters } from "./filters.js";
import {
  getActiveScoreConfig,
  getActiveScoreMeta,
  getBaselinePool,
  getMetricCatalog,
  getPlayerMetricPct,
  resolvePlayerActiveScore,
} from "./scoring.js";
import {
  clubImgUrl,
  clubNameOf,
  escapeHtml,
  formatPlayerValue,
  formatStat,
  getThemeColors,
  parsePlayerPositions,
  personImgUrl,
  playerName,
} from "./utils.js";

let radarResizeObs = null;
let radarResizeRaf = null;
let progressionResizeObs = null;
let progressionResizeRaf = null;

export function syncScatterPresetSelect(position) {
  if (!els.scatterPreset) return;
  const presets = SCATTER_PRESETS[position] || [];
  const x = els.scatterX.value;
  const y = els.scatterY.value;
  const matchIdx = presets.findIndex((p) => p.x === x && p.y === y);
  els.scatterPreset.value = matchIdx >= 0 ? String(matchIdx) : "";
}

export function populateScatterAxes(dataset, preserveAxes) {
  const catalog = getMetricCatalog(dataset);
  const prevX = els.scatterX.value;
  const prevY = els.scatterY.value;

  const defaultItems = dataset.metrics || [];
  const grouped = new Map();
  for (const m of catalog.list) {
    if (catalog.defaultKeys.has(m.key)) continue;
    if (!grouped.has(m.category)) grouped.set(m.category, []);
    grouped.get(m.category).push(m);
  }

  const optHtml = [
    `<optgroup label="Position Defaults">${defaultItems
      .map((m) => `<option value="${escapeHtml(m.key)}">${escapeHtml(m.label)}</option>`)
      .join("")}</optgroup>`,
    ...[...grouped.entries()].map(
      ([cat, items]) =>
        `<optgroup label="${escapeHtml(cat)}">${items
          .map((m) => `<option value="${escapeHtml(m.key)}">${escapeHtml(m.label)}</option>`)
          .join("")}</optgroup>`
    ),
  ].join("");

  els.scatterX.innerHTML = optHtml;
  els.scatterY.innerHTML = optHtml;

  const [defX, defY] = DEFAULT_AXES[dataset.position] || [defaultItems[0]?.key, defaultItems[1]?.key];
  els.scatterX.value = preserveAxes && catalog.byKey.has(prevX) ? prevX : defX;
  els.scatterY.value = preserveAxes && catalog.byKey.has(prevY) ? prevY : defY;

  if (els.scatterPreset) {
    const presets = SCATTER_PRESETS[dataset.position] || [];
    els.scatterPreset.innerHTML = [
      `<option value="">Custom Axes</option>`,
      ...presets.map((p, idx) => `<option value="${idx}">${escapeHtml(p.label)}</option>`),
    ].join("");
    syncScatterPresetSelect(dataset.position);
  }
}

function syncResetZoomButton() {
  if (!els.btnResetZoom) return;
  els.btnResetZoom.classList.toggle("is-pending", Boolean(state.scatterZoomed));
}

export function resetScatterZoom() {
  if (!state.scatterChart) return;
  state.scatterZoomed = false;
  syncResetZoomButton();
  state.scatterChart.dispatchAction({ type: "dataZoom", dataZoomIndex: 0, start: 0, end: 100 });
  state.scatterChart.dispatchAction({ type: "dataZoom", dataZoomIndex: 1, start: 0, end: 100 });
}

export function ensureScatterChart(onPlayerClick) {
  if (state.scatterChart || !window.echarts || !els.scatterChart) return;
  state.scatterChart = window.echarts.init(els.scatterChart, null, { renderer: "canvas" });
  state.scatterChart.on("click", (params) => {
    const player = params?.data?.player;
    const ds = activeDataset();
    if (player && ds && onPlayerClick) onPlayerClick(player, ds);
  });
  state.scatterChart.on("datazoom", (ev) => {
    const batch = ev?.batch?.[0] || ev;
    const isFull =
      batch &&
      (batch.startValue == null && batch.endValue == null && (batch.start === 0 || batch.start === undefined) && (batch.end === 100 || batch.end === undefined));
    state.scatterZoomed = !isFull;
    syncResetZoomButton();
  });
  state.scatterChart.on("restore", () => {
    state.scatterZoomed = false;
    syncResetZoomButton();
  });
  if ("ResizeObserver" in window) {
    state.scatterResizeObs = new ResizeObserver(() => {
      if (state.scatterResizeRaf) cancelAnimationFrame(state.scatterResizeRaf);
      state.scatterResizeRaf = requestAnimationFrame(() => {
        state.scatterChart?.resize();
      });
    });
    state.scatterResizeObs.observe(els.scatterChart);
  }
}

export function renderScatter(dataset, onPlayerClick) {
  ensureScatterChart(onPlayerClick);
  if (!state.scatterChart) return;

  const catalog = getMetricCatalog(dataset);
  const xKey = els.scatterX.value;
  const yKey = els.scatterY.value;
  const xMeta = catalog.byKey.get(xKey) || dataset.metrics[0];
  const yMeta = catalog.byKey.get(yKey) || dataset.metrics[1];

  const theme = getThemeColors();
  const benchUid = els.benchmark.value;

  const others = [];
  const hull = [];
  const shortlisted = [];
  let sumX = 0;
  let sumY = 0;
  let minX = Infinity;
  let maxX = -Infinity;
  let minY = Infinity;
  let maxY = -Infinity;

  for (const p of state.filtered) {
    const rawX = p[xKey];
    const rawY = p[yKey];
    if (rawX === null || rawX === undefined || rawX === "" || rawY === null || rawY === undefined || rawY === "") {
      continue;
    }
    const x = Number(rawX);
    const y = Number(rawY);
    if (!Number.isFinite(x) || !Number.isFinite(y)) continue;
    sumX += x;
    sumY += y;
    if (x < minX) minX = x;
    if (x > maxX) maxX = x;
    if (y < minY) minY = y;
    if (y > maxY) maxY = y;

    const isBench = p.uid === benchUid;
    const isShortlisted = Boolean(state.shortlist[p.uid]);
    const pt = {
      value: [x, y],
      player: p,
      isBench,
      isShortlisted,
    };
    if (p.is_hull) {
      if (isBench) {
        pt.symbol = isShortlisted ? "roundRect" : "diamond";
        pt.symbolSize = isShortlisted ? 17 : 16;
        pt.itemStyle = {
          color: theme.accent,
          borderColor: isShortlisted ? theme.positive : theme.text,
          borderWidth: 2.5,
        };
      } else if (isShortlisted) {
        pt.symbol = "roundRect";
        pt.symbolSize = 13;
        pt.itemStyle = {
          color: theme.accent,
          borderColor: theme.positive,
          borderWidth: 2.5,
        };
      } else {
        pt.itemStyle = { borderColor: theme.surface, borderWidth: 1.5 };
      }
      hull.push(pt);
    } else if (isShortlisted) {
      pt.itemStyle = isBench
        ? { borderColor: theme.text, borderWidth: 2.5 }
        : { borderColor: theme.surface, borderWidth: 1.5 };
      if (isBench) pt.symbolSize = 15;
      shortlisted.push(pt);
    } else {
      others.push(pt);
    }
  }

  // Ensure ★ Benchmark is evaluated first by ECharts hideOverlap labelLayout
  hull.sort((a, b) => (b.isBench ? 1 : 0) - (a.isBench ? 1 : 0));

  const totalCount = others.length + hull.length + shortlisted.length;
  state.lastScatterPointCount = totalCount;
  state.scatterZoomed = false;
  syncResetZoomButton();
  const avgX = totalCount ? sumX / totalCount : 0;
  const avgY = totalCount ? sumY / totalCount : 0;
  let eliteCount = 0;
  if (totalCount) {
    const checkElite = (pt) => {
      const [x, y] = pt.value;
      const okX = xMeta.higher_is_better ? x >= avgX : x <= avgX;
      const okY = yMeta.higher_is_better ? y >= avgY : y <= avgY;
      if (okX && okY) eliteCount += 1;
    };
    others.forEach(checkElite);
    hull.forEach(checkElite);
    shortlisted.forEach(checkElite);
  }
  state.lastScatterEliteCount = eliteCount;
  if (!totalCount) {
    minX = 0;
    maxX = 1;
    minY = 0;
    maxY = 1;
  }

  const spanX = maxX - minX || 1;
  const spanY = maxY - minY || 1;
  const padMinX = minX - spanX * 0.04;
  const padMaxX = maxX + spanX * 0.04;
  const padMinY = minY - spanY * 0.04;
  const padMaxY = maxY + spanY * 0.04;

  const xStart = xMeta.higher_is_better ? avgX : padMinX;
  const xEnd = xMeta.higher_is_better ? padMaxX : avgX;
  const yStart = yMeta.higher_is_better ? avgY : padMinY;
  const yEnd = yMeta.higher_is_better ? padMaxY : avgY;
  const elitePos = `${yMeta.higher_is_better ? "insideTop" : "insideBottom"}${xMeta.higher_is_better ? "Right" : "Left"}`;
  const yAvgLabelPos = "insideEndTop";
  const xAvgLabelPos = "insideEndTop";

  const markLine = totalCount
    ? {
        silent: true,
        z: 1,
        symbol: ["none", "none"],
        lineStyle: { color: theme.muted, type: "dashed", width: 1.1 },
        label: {
          color: theme.muted,
          backgroundColor: theme.surface,
          borderRadius: 3,
          padding: [2, 4],
          distance: 4,
          fontSize: 10,
          formatter: (param) =>
            param.data.xAxis !== undefined
              ? `Avg ${formatStat(xKey, avgX)}`
              : `Avg ${formatStat(yKey, avgY)}`,
        },
        data: [
          { xAxis: avgX, label: { position: xAvgLabelPos } },
          { yAxis: avgY, label: { position: yAvgLabelPos } },
        ],
      }
    : undefined;

  const markArea = totalCount
    ? {
        silent: true,
        itemStyle: { color: theme.quadrantFill },
        label: {
          show: true,
          position: elitePos,
          distance: 8,
          color: theme.accent,
          backgroundColor: theme.surface,
          borderRadius: 4,
          padding: [2, 6],
          fontSize: 10,
          fontWeight: 700,
        },
        data: [[{ name: "Elite Quadrant", coord: [xStart, yStart] }, { coord: [xEnd, yEnd] }]],
      }
    : undefined;

  const markOwnerIdx = others.length > 0 ? 0 : hull.length > 0 ? 1 : shortlisted.length > 0 ? 2 : -1;
  const clubLabel = state.meta?.club_short_name || "Managed Club";
  const activeScoreMeta = getActiveScoreMeta(dataset);
  const scoreTooltipLabel = activeScoreMeta?.label === "Overall Moneyball Score" ? "Score" : activeScoreMeta?.label || "Score";
  const missingAxesCount = Math.max(0, state.filtered.length - totalCount);
  state.lastScatterOmittedCount = totalCount > 0 ? missingAxesCount : 0;

  const poolOpacity = others.length > 1500 ? 0.58 : others.length > 500 ? 0.72 : 0.88;
  const emptyGraphic = !totalCount
    ? [
        {
          type: "text",
          left: "center",
          top: "middle",
          style: {
            text: state.filtered.length
              ? "No metric values available for current axes"
              : "No matching players to plot — adjust filters above",
            fill: theme.muted,
            font: "600 13px -apple-system, BlinkMacSystemFont, sans-serif",
          },
        },
      ]
    : [];
  const isNarrowScatter = Boolean(els.scatterChart?.clientWidth && els.scatterChart.clientWidth < 600);
  const option = {
    animationDuration: 220,
    graphic: emptyGraphic,
    grid: { left: 60, right: 28, top: isNarrowScatter ? 72 : 46, bottom: 48 },
    legend: {
      type: "scroll",
      top: isNarrowScatter ? 4 : 8,
      left: isNarrowScatter ? 8 : 12,
      right: isNarrowScatter ? 8 : 96,
      itemWidth: isNarrowScatter ? 12 : 16,
      itemGap: isNarrowScatter ? 8 : 12,
      textStyle: { color: theme.text, fontSize: isNarrowScatter ? 11 : 12 },
      pageIconColor: theme.accent,
      pageIconInactiveColor: theme.muted,
    },
    toolbox: {
      right: isNarrowScatter ? 8 : 12,
      top: isNarrowScatter ? 32 : 6,
      iconStyle: { borderColor: theme.muted },
      feature: {
        dataZoom: { title: { zoom: "Box Zoom", back: "Undo Zoom" } },
        myResetZoom: {
          show: true,
          title: "Reset Zoom",
          icon: "path://M12 5V1L7 6l5 5V7c3.31 0 6 2.69 6 6s-2.69 6-6 6-6-2.69-6-6H4c0 4.42 3.58 8 8 8s8-3.58 8-8-3.58-8-8-8z",
          onclick: () => resetScatterZoom(),
        },
      },
    },
    dataZoom: [
      { type: "inside", xAxisIndex: 0, filterMode: "none", zoomOnMouseWheel: "ctrl" },
      { type: "inside", yAxisIndex: 0, filterMode: "none", zoomOnMouseWheel: "ctrl" },
    ],
    tooltip: {
      trigger: "item",
      confine: true,
      backgroundColor: theme.surface,
      borderColor: theme.border,
      borderWidth: 1,
      textStyle: { color: theme.text, fontSize: 12 },
      formatter: (params) => {
        const p = params?.data?.player;
        if (!p) return "";
        const name = escapeHtml(playerName(p));
        const club = escapeHtml(clubNameOf(p));
        const posStr = escapeHtml(parsePlayerPositions(p.positions).join(", ") || "—");
        return `
          <div class="scatter-tt">
            <div class="scatter-tt-head">
              <img class="scatter-tt-avatar" src="${personImgUrl(p)}" alt="">
              <div>
                <strong>${name}</strong> (Age ${escapeHtml(p.age ?? "?")})<br>
                <span class="scatter-tt-club">
                  <img class="scatter-tt-crest" src="${clubImgUrl(p.club_img_id || p.club_uid, clubNameOf(p))}" alt="">
                  ${club} · ${escapeHtml(p.league || "")}
                </span>
              </div>
            </div>
            <div>Pos: ${posStr} · Mins: ${escapeHtml(p.minutes ?? "—")}</div>
            <div>
              ${escapeHtml(xMeta.label)}: <strong>${formatStat(xKey, p[xKey])}</strong><br>
              ${escapeHtml(yMeta.label)}: <strong>${formatStat(yKey, p[yKey])}</strong>
            </div>
            <div>Value: ${escapeHtml(formatPlayerValue(p))} · ${escapeHtml(scoreTooltipLabel)}: <strong>${
              p.active_score != null && Number.isFinite(Number(p.active_score))
                ? Number(p.active_score).toFixed(1)
                : "—"
            }</strong>${
              p.proj_active_score != null && Number.isFinite(Number(p.proj_active_score))
                ? ` · Proj${p.proj_active_target ? ` (${escapeHtml(p.proj_active_target)})` : ""}: <strong>${Number(
                    p.proj_active_score
                  ).toFixed(1)}</strong>${
                    p.proj_active_delta != null && Number(p.proj_active_delta) !== 0
                      ? ` (${Number(p.proj_active_delta) > 0 ? "+" : ""}${Number(p.proj_active_delta).toFixed(1)})`
                      : ""
                  }${
                    p.proj_active_is_proxy || p.league_tier === "other"
                      ? ` <span class="scatter-tt-proxy">(Proxy${
                          (p.proj_active_eff_rep ?? p.league_rep_proxy) != null
                            ? ` Est. ~${Math.round(Number(p.proj_active_eff_rep ?? p.league_rep_proxy))}`
                            : ""
                        })</span>`
                      : ""
                  }`
                : ""
            }${
              p.tracking_reliable === false || p.proj_active_tracking_reliable === false
                ? ` · <span class="scatter-tt-quickme">Partial Quick-ME</span>`
                : ""
            }${
              params?.data?.isBench ? ` · <strong>★ Benchmark</strong>` : ""
            }${
              params?.data?.isShortlisted ? ` · <strong style="color:${theme.positive}">★ Shortlisted</strong>` : ""
            }</div>
          </div>
        `;
      },
    },
    xAxis: {
      type: "value",
      name: xMeta.label,
      nameLocation: "middle",
      nameGap: 28,
      nameTextStyle: { color: theme.text, fontWeight: 700, fontSize: 12 },
      axisLabel: { color: theme.muted, fontSize: 11, formatter: (v) => formatStat(xKey, v) },
      splitLine: { lineStyle: { color: theme.gridLine } },
      scale: true,
    },
    yAxis: {
      type: "value",
      name: yMeta.label,
      nameLocation: "middle",
      nameGap: 44,
      nameTextStyle: { color: theme.text, fontWeight: 700, fontSize: 12 },
      axisLabel: { color: theme.muted, fontSize: 11, formatter: (v) => formatStat(yKey, v) },
      splitLine: { lineStyle: { color: theme.gridLine } },
      scale: true,
    },
    series: [
      {
        name: "Target Pool",
        type: "scatter",
        large: true,
        largeThreshold: 2000,
        progressive: 0,
        symbolSize: 8,
        itemStyle: { color: theme.poolDot, opacity: poolOpacity },
        emphasis: { scale: 1.5, itemStyle: { opacity: 1, borderColor: theme.text, borderWidth: 1.5 } },
        z: 2,
        data: others,
        markLine: markOwnerIdx === 0 ? markLine : undefined,
        markArea: markOwnerIdx === 0 ? markArea : undefined,
      },
      {
        name: clubLabel,
        type: "scatter",
        large: false,
        emphasis: { scale: 1.35 },
        symbol: "diamond",
        symbolSize: (val, params) => params?.data?.symbolSize || (params?.data?.isBench ? 16 : 12),
        itemStyle: { color: theme.accent, opacity: 1 },
        label: {
          show: true,
          position: "top",
          distance: 5,
          formatter: (params) => {
            const name = playerName(params?.data?.player);
            return params?.data?.isBench ? `★ ${name}` : name;
          },
          color: theme.accent,
          backgroundColor: theme.surface,
          borderColor: theme.border,
          borderWidth: 0.5,
          borderRadius: 3,
          padding: [1, 4],
          fontWeight: 700,
          fontSize: 11,
        },
        labelLayout: { hideOverlap: true, moveOverlap: "shiftY" },
        z: 6,
        data: hull,
        markLine: markOwnerIdx === 1 ? markLine : undefined,
        markArea: markOwnerIdx === 1 ? markArea : undefined,
      },
      {
        name: "Shortlisted",
        type: "scatter",
        large: false,
        emphasis: { scale: 1.35 },
        symbol: "triangle",
        symbolSize: 11,
        itemStyle: { color: theme.positive, opacity: 1 },
        z: 5,
        data: shortlisted,
        markLine: markOwnerIdx === 2 ? markLine : undefined,
        markArea: markOwnerIdx === 2 ? markArea : undefined,
      },
    ],
  };

  state.scatterChart.setOption(option, { notMerge: true });
}

export function getProfileDisplayMetrics(dataset) {
  const catalog = getMetricCatalog(dataset);
  const base = [...(dataset.metrics || [])];
  const seen = new Set(base.map((m) => m.key));
  const cfg = dataset.position === state.pos ? state.scoreConfig : null;
  for (const item of cfg?.metrics || []) {
    if (!item.enabled || seen.has(item.key)) continue;
    const cat = catalog.byKey.get(item.key);
    if (!cat) continue;
    seen.add(item.key);
    base.push(cat);
  }
  return base;
}

export function getRadarMetrics(dataset) {
  const all = getProfileDisplayMetrics(dataset);
  if (all.length <= RADAR_MAX_AXES) {
    return { metrics: all, totalCount: all.length, truncated: false };
  }
  const baseKeys = new Set((dataset.metrics || []).map((m) => m.key));
  const cfg = getActiveScoreConfig(dataset);
  const enabledSet = new Set((cfg?.metrics || []).filter((m) => m.enabled).map((m) => m.key));
  const weightMap = new Map((cfg?.metrics || []).filter((m) => m.enabled).map((m) => [m.key, m.weight]));
  const enabledBase = all.filter((m) => baseKeys.has(m.key) && enabledSet.has(m.key));
  const enabledExtras = all
    .filter((m) => !baseKeys.has(m.key) && enabledSet.has(m.key))
    .sort((a, b) => (weightMap.get(b.key) ?? 0) - (weightMap.get(a.key) ?? 0));
  const disabledBase = all.filter((m) => baseKeys.has(m.key) && !enabledSet.has(m.key));
  const combined = [...enabledBase, ...enabledExtras, ...disabledBase].slice(0, RADAR_MAX_AXES);
  return { metrics: combined, totalCount: all.length, truncated: true };
}

function formatOrdinal(n) {
  const num = Math.round(Number(n));
  if (!Number.isFinite(num)) return String(n);
  const mod100 = num % 100;
  if (mod100 >= 11 && mod100 <= 13) return `${num}th`;
  switch (num % 10) {
    case 1:
      return `${num}st`;
    case 2:
      return `${num}nd`;
    case 3:
      return `${num}rd`;
    default:
      return `${num}th`;
  }
}

function formatRadarScaleValue(pct, method) {
  if (pct === null || pct === undefined) return "n/a";
  if (method === "zscore") return `${pct} (Z)`;
  if (method === "minmax") return `${pct} (MM)`;
  return formatOrdinal(pct);
}

export function renderRadar(player, compareInput, dataset, baseline, clubLabelOrFn) {
  if (!window.echarts || !els.radarChart) return;
  if (!state.radarChart) {
    state.radarChart = window.echarts.init(els.radarChart, null, { renderer: "canvas" });
  }
  if (!radarResizeObs && "ResizeObserver" in window) {
    radarResizeObs = new ResizeObserver(() => {
      if (radarResizeRaf) cancelAnimationFrame(radarResizeRaf);
      radarResizeRaf = requestAnimationFrame(() => state.radarChart?.resize());
    });
    radarResizeObs.observe(els.radarChart);
  }
  state.radarChart.resize();

  const theme = getThemeColors();
  const { metrics, totalCount, truncated } = getRadarMetrics(dataset);
  const compareList = Array.isArray(compareInput)
    ? compareInput.filter(Boolean).slice(0, 3)
    : compareInput
      ? [compareInput]
      : [];
  const allPlotted = [player, ...compareList];
  const rawMatrix = allPlotted.map((p) => metrics.map((m) => getPlayerMetricPct(p, m.key, dataset, baseline)));

  const plotted = [];
  const excludedMetrics = [];
  const partialNotes = [];
  metrics.forEach((m, idx) => {
    const missingFor = allPlotted
      .filter((_, pi) => rawMatrix[pi][idx] === null || rawMatrix[pi][idx] === undefined)
      .map((p) => playerName(p));
    if (missingFor.length === 0) {
      plotted.push({ metric: m, origIdx: idx });
    } else if (missingFor.length < allPlotted.length) {
      partialNotes.push(`${m.label} (${missingFor.join(", ")})`);
    } else {
      excludedMetrics.push(m);
    }
  });

  const activeMeta = getActiveScoreMeta(dataset);
  const method = activeMeta?.method || "percentile";
  const methodLabel = activeMeta?.methodLabel || METHOD_LABELS[method] || "Percentile";

  const indicators = plotted.map(({ metric }) => ({
    name: metric.label.replace(" / 90", ""),
    min: 0,
    max: 100,
  }));

  if (els.dialogRadarNote) {
    const notes = [];
    if (truncated) notes.push(`Radar shows ${metrics.length} of ${totalCount} metrics. See all metrics below.`);
    if (!plotted.length) {
      notes.push("Unavailable metrics: no radar metrics have data for all plotted player(s) (never replaced with 0).");
      if (partialNotes.length) {
        notes.push(`Partially unavailable axes excluded: ${partialNotes.slice(0, 3).join("; ")}${partialNotes.length > 3 ? ` (+${partialNotes.length - 3} more)` : ""}.`);
      }
    } else {
      if (excludedMetrics.length) {
        notes.push(`Unavailable metrics excluded from radar (no data): ${excludedMetrics.map((m) => m.label).join(", ")}.`);
      }
      if (partialNotes.length) {
        notes.push(`Excluded from radar (unavailable: ${partialNotes.slice(0, 3).join("; ")}${partialNotes.length > 3 ? ` (+${partialNotes.length - 3} more)` : ""}; never coerced to 0 — see metrics below).`);
      }
    }
    if (method !== "percentile") {
      notes.push(`Scale: ${methodLabel} (0–100).`);
    }
    if (notes.length) {
      els.dialogRadarNote.textContent = notes.join(" ");
      els.dialogRadarNote.hidden = false;
    } else {
      els.dialogRadarNote.hidden = true;
    }
  }

  if (!plotted.length) {
    state.radarChart.setOption(
      {
        animationDuration: 150,
        graphic: [
          {
            type: "text",
            left: "center",
            top: "middle",
            style: {
              text: "No shared available metrics for radar",
              fill: theme.muted,
              font: "600 12px -apple-system, BlinkMacSystemFont, sans-serif",
            },
          },
        ],
        series: [],
      },
      { notMerge: true }
    );
    return;
  }

  const labelForCmp = (cmp) => {
    if (typeof clubLabelOrFn === "function") return clubLabelOrFn(cmp);
    return clubLabelOrFn || clubNameOf(cmp);
  };

  const plottedMetrics = plotted.map((p) => p.metric);
  const toSeriesEntry = (p, pi, name, color, symbol, lineType, areaOpacity) => {
    const pcts = plotted.map(({ origIdx }) => rawMatrix[pi][origIdx]);
    return {
      value: pcts,
      pcts,
      player: p,
      name,
      symbol,
      areaStyle: { color, opacity: areaOpacity },
      lineStyle: { color, width: 2.3, type: lineType },
      itemStyle: { color },
    };
  };

  const seriesData = [
    toSeriesEntry(player, 0, playerName(player), theme.accent, "circle", "solid", 0.28),
  ];
  const cmpPalette = [
    { color: theme.compare, symbol: "diamond", lineType: "dashed", opacity: 0.2 },
    { color: theme.compare2, symbol: "triangle", lineType: "dotted", opacity: 0.14 },
    { color: theme.compare3, symbol: "rect", lineType: "dashDot", opacity: 0.14 },
  ];
  compareList.forEach((cmp, idx) => {
    const sty = cmpPalette[idx] || cmpPalette[0];
    seriesData.push(
      toSeriesEntry(
        cmp,
        idx + 1,
        `${playerName(cmp)} (${labelForCmp(cmp)})`,
        sty.color,
        sty.symbol,
        sty.lineType,
        sty.opacity
      )
    );
  });

  const isNarrowRadar = Boolean(els.radarChart?.clientWidth && els.radarChart.clientWidth < 460);
  state.radarChart.setOption(
    {
      animationDuration: 200,
      graphic: [],
      tooltip: {
        trigger: "item",
        confine: true,
        backgroundColor: theme.surface,
        borderColor: theme.border,
        textStyle: { color: theme.text, fontSize: 12 },
        formatter: (params) => {
          const entry = params?.data;
          if (!entry?.player) return "";
          const lines = plottedMetrics.map((m, i) => {
            const raw = formatStat(m.key, entry.player[m.key]);
            const pct = entry.pcts?.[i];
            const pctStr = formatRadarScaleValue(pct, method);
            return `<div style="display:flex;justify-content:space-between;gap:12px"><span>${escapeHtml(m.label)}</span><strong>${escapeHtml(raw)} <span style="opacity:.75">(${pctStr})</span></strong></div>`;
          });
          return `<div style="min-width:210px"><strong>${escapeHtml(entry.name)}</strong><div style="margin-top:4px;font-size:11px">${lines.join("")}</div></div>`;
        },
      },
      legend: {
        type: "scroll",
        bottom: 4,
        left: 12,
        right: 12,
        itemWidth: isNarrowRadar ? 12 : 16,
        itemGap: isNarrowRadar ? 8 : 12,
        textStyle: { color: theme.text, fontSize: 11 },
        pageIconColor: theme.accent,
        pageIconInactiveColor: theme.muted,
        pageTextStyle: { color: theme.muted, fontSize: 10 },
      },
      radar: {
        radius: isNarrowRadar ? "52%" : "58%",
        center: ["50%", "46%"],
        indicator: indicators,
        splitNumber: 5,
        axisName: {
          color: theme.text,
          fontSize: isNarrowRadar ? 9.5 : 10.5,
          fontWeight: 600,
          width: isNarrowRadar ? 72 : 96,
          overflow: "truncate",
        },
        splitLine: { lineStyle: { color: theme.gridLine } },
        splitArea: { areaStyle: { color: ["transparent"] } },
        axisLine: { lineStyle: { color: theme.gridLine } },
      },
      series: [
        {
          type: "radar",
          symbolSize: 5,
          data: seriesData,
        },
      ],
    },
    { notMerge: true }
  );
}

function unpackCareerRows(careerData, uid) {
  if (!careerData || !uid) return [];
  if (Array.isArray(careerData.fields) && careerData.by_uid) {
    const rawRows = careerData.by_uid[uid];
    if (!Array.isArray(rawRows)) return [];
    return rawRows.map((arr) => {
      const obj = {};
      careerData.fields.forEach((f, idx) => {
        if (arr[idx] !== null && arr[idx] !== undefined) obj[f] = arr[idx];
      });
      return obj;
    });
  }
  return Array.isArray(careerData[uid]) ? careerData[uid] : [];
}

async function loadCareerHistory(season) {
  const key = season || "latest";
  if (state.careerHistoryCache.has(key)) return state.careerHistoryCache.get(key);
  const url = season ? `/seasons/${encodeURIComponent(season)}/data/career_history.json` : "data/career_history.json";
  try {
    const resp = await fetch(url);
    if (!resp.ok) {
      state.careerHistoryCache.set(key, null);
      return null;
    }
    const data = await resp.json();
    state.careerHistoryCache.set(key, data || null);
    return data || null;
  } catch {
    state.careerHistoryCache.set(key, null);
    return null;
  }
}

export async function renderPlayerProgression(player, position, season, openToken, loadPositionFn, comparePlayers = []) {
  const setProgressionNote = (text = "") => {
    const wrap = els.progressionChart?.parentElement;
    if (!wrap) return;
    let noteEl = document.getElementById("dialog-progression-note");
    if (!text) {
      if (noteEl) noteEl.hidden = true;
      return;
    }
    if (!noteEl) {
      noteEl = document.createElement("p");
      noteEl.id = "dialog-progression-note";
      noteEl.className = "subtitle radar-note";
      wrap.append(noteEl);
    }
    noteEl.textContent = text;
    noteEl.hidden = false;
  };

  const hasSaveHistory = Boolean(state.meta?.has_career_history);
  if (state.seasons.length < 2 && !hasSaveHistory) {
    setProgressionNote("");
    els.progressionChart.hidden = true;
    els.dialogProgressionEmpty.hidden = false;
    els.dialogProgressionEmpty.textContent = `One season available (${season || "current"}).`;
    return;
  }

  const allSeasonsCached = state.seasons.every((entry) =>
    state.cache.has(`${entry.season || "latest"}:${position}`)
  );
  if (!allSeasonsCached) {
    setProgressionNote("");
    els.progressionChart.hidden = true;
    els.dialogProgressionEmpty.hidden = false;
    els.dialogProgressionEmpty.textContent = "Loading past seasons...";
  }

  const history = [];
  const seenSeasons = new Set();
  const compareArr = Array.isArray(comparePlayers) ? comparePlayers.filter(Boolean) : comparePlayers ? [comparePlayers] : [];
  const primaryCmp = compareArr[0] || null;
  const cmpHistory = new Map();
  const loadedDatasets = [];
  const seasonsToLoad = state.seasons.length ? state.seasons : [{ season }];
  const [settled, saveCareer] = await Promise.all([
    Promise.allSettled(
      seasonsToLoad.map(async (entry) => ({
        season: entry.season,
        ds: await loadPositionFn(position, entry.season),
      }))
    ),
    hasSaveHistory ? loadCareerHistory(season || state.season) : Promise.resolve(null),
  ]);
  for (const res of settled) {
    if (res.status !== "fulfilled" || !res.value?.ds) continue;
    const { season: entrySeason, ds } = res.value;
    loadedDatasets.push(ds);
    const match = ds.players.find((p) => p.uid === player.uid);
    if (match) {
      const sKey = entrySeason || ds.season || "current";
      seenSeasons.add(sKey);
      history.push({ season: sKey, row: match, ds });
    }
    if (primaryCmp) {
      const cmpMatch = ds.players.find((p) => p.uid === primaryCmp.uid);
      if (cmpMatch) cmpHistory.set(entrySeason || ds.season || "current", cmpMatch);
    }
  }
  if (saveCareer) {
    for (const entry of unpackCareerRows(saveCareer, player.uid)) {
      if (!entry?.season || seenSeasons.has(entry.season)) continue;
      seenSeasons.add(entry.season);
      history.push({ season: entry.season, row: entry, ds: null });
    }
    if (primaryCmp) {
      for (const entry of unpackCareerRows(saveCareer, primaryCmp.uid)) {
        if (!entry?.season || cmpHistory.has(entry.season)) continue;
        cmpHistory.set(entry.season, entry);
      }
    }
  }

  if (!els.playerDialog.open || state.dialogOpenToken !== openToken) return;

  history.sort((a, b) => collator.compare(a.season, b.season));
  if (history.length < 2) {
    setProgressionNote("");
    els.progressionChart.hidden = true;
    if (els.dialogProgressionMetric) els.dialogProgressionMetric.hidden = true;
    els.dialogProgressionEmpty.hidden = false;
    els.dialogProgressionEmpty.textContent = history.length ? "One season available for this player." : "No archived progression data.";
    return;
  }

  els.dialogProgressionEmpty.hidden = true;
  els.progressionChart.hidden = false;

  if (!window.echarts) return;
  if (!state.progressionChart) {
    state.progressionChart = window.echarts.init(els.progressionChart, null, { renderer: "canvas" });
  }
  if (!progressionResizeObs && "ResizeObserver" in window) {
    progressionResizeObs = new ResizeObserver(() => {
      if (progressionResizeRaf) cancelAnimationFrame(progressionResizeRaf);
      progressionResizeRaf = requestAnimationFrame(() => state.progressionChart?.resize());
    });
    progressionResizeObs.observe(els.progressionChart);
  }
  state.progressionChart.resize();

  const theme = getThemeColors();
  const posCacheKey = `${season || state.season || "latest"}:${position}`;
  const dsForPos =
    state.cache.get(posCacheKey) ||
    (activeDataset()?.position === position ? activeDataset() : null) ||
    loadedDatasets[0] ||
    null;
  const catalog = dsForPos ? getMetricCatalog(dsForPos) : null;
  const [def1, def2] = PROGRESSION_AXES[position] || PROGRESSION_AXES.ST;

  if (els.dialogProgressionMetric && catalog) {
    const prevMetric = els.dialogProgressionMetric.value;
    els.dialogProgressionMetric.innerHTML = [
      `<option value="">Position Pair (Default)</option>`,
      ...catalog.list.map((m) => `<option value="${escapeHtml(m.key)}">${escapeHtml(m.label)}</option>`),
    ].join("");
    els.dialogProgressionMetric.value = prevMetric && catalog.byKey.has(prevMetric) ? prevMetric : "";
    els.dialogProgressionMetric.hidden = false;
    els.dialogProgressionMetric.onchange = () => {
      renderPlayerProgression(player, position, season, openToken, loadPositionFn, state.activeComparePlayers || []);
    };
  }

  const customMetric = els.dialogProgressionMetric?.value || "";
  const m1Key = customMetric || def1;
  const m2Key = customMetric ? "" : def2;
  const fallbackLabels = {
    npxg_p90: "np-xG / 90",
    xa_p90: "xA / 90",
    prog_passes_p90: "Prog Passes / 90",
    tackles_cmp_p90: "Tackles / 90",
    headers_won_p90: "Headers Won / 90",
    headers_won_pct: "Headers Won %",
    xg_prevented_p90: "xG Prevented / 90",
    goals_allowed_p90: "Goals Allowed / 90",
  };
  const activeCfg = dsForPos ? getActiveScoreConfig(dsForPos) : null;
  const activeMeta = dsForPos ? getActiveScoreMeta(dsForPos) : null;
  const cfgByKey = new Map((activeCfg?.metrics || []).map((item) => [item.key, item]));
  const isLowerBetter = (k) => {
    if (!k) return false;
    const cfgItem = cfgByKey.get(k);
    if (cfgItem) return cfgItem.higher_is_better === false;
    const cat = catalog?.byKey.get(k);
    if (cat) return cat.higher_is_better === false;
    return k === "goals_allowed_p90" || k === "sot_faced_p90";
  };

  const m1BaseLabel = catalog?.byKey.get(m1Key)?.label || fallbackLabels[m1Key] || m1Key;
  const m2BaseLabel = m2Key ? catalog?.byKey.get(m2Key)?.label || fallbackLabels[m2Key] || m2Key : "";
  const m1Label = `${m1BaseLabel}${isLowerBetter(m1Key) ? " ↓" : ""}`;
  const m2Label = m2BaseLabel ? `${m2BaseLabel}${isLowerBetter(m2Key) ? " ↓" : ""}` : "";

  const scalar = readScalarFilters();
  const isCustomScore = Boolean(
    activeCfg && (activeCfg.roleSlug === "__custom_draft__" || activeCfg.roleSlug?.startsWith("custom:"))
  );
  const isNonPercentile = Boolean(activeCfg && activeCfg.method && activeCfg.method !== "percentile");
  const useDynamicScore = Boolean(
    dsForPos && (isCustomScore || isNonPercentile || scalar.dynamicPct || scalar.agePeerPct || scalar.shrinkRates)
  );

  const activeSlug = activeCfg?.roleSlug || "overall";
  const roleInfo = activeSlug && activeSlug !== "overall" ? dsForPos?.roles?.[activeSlug] : null;
  const scoreField = roleInfo ? `score_${activeSlug}` : "score_overall";
  const baseScoreLabel = activeMeta
    ? activeMeta.label === "Overall Moneyball Score"
      ? "Overall Score"
      : `${activeMeta.label} Score`
    : roleInfo
      ? `${roleInfo.label} Score`
      : "Overall Score";
  const methodTag = activeMeta?.method && activeMeta.method !== "percentile" ? ` (${activeMeta.methodLabel})` : "";
  const scoreLabel = `${baseScoreLabel}${methodTag}`;

  const numOrNull = (val) =>
    val !== null && val !== undefined && val !== "" && Number.isFinite(Number(val)) ? Number(val) : null;

  const seasonScores = history.map((h) => {
    if (useDynamicScore && h.ds) {
      const seasonBaseline = getBaselinePool(h.ds, scalar.minMins, scalar.minRep, scalar.dynamicPct, {
        agePeerPct: scalar.agePeerPct,
        shrinkRates: scalar.shrinkRates,
      });
      return numOrNull(resolvePlayerActiveScore(h.row, h.ds, seasonBaseline).score);
    }
    return numOrNull(roleInfo ? h.row[scoreField] : h.row.score_overall);
  });

  const xLabels = history.map((h) => h.season);
  const showCmpSeries = Boolean(primaryCmp && cmpHistory.size >= 1);
  if (showCmpSeries && compareArr.length > 1) {
    setProgressionNote(`Progression compares primary selection (${playerName(primaryCmp)}) only.`);
  } else {
    setProgressionNote("");
  }

  const isPctMetric = (k) => k.endsWith("_pct") || k === "save_pct" || k === "clean_sheet_pct";
  const leftAxisName = customMetric
    ? m1Label
    : isPctMetric(m1Key) && (!m2Key || isPctMetric(m2Key))
      ? "%"
      : "Per-90";

  state.progressionChart.setOption(
    {
      animationDuration: 200,
      grid: { left: 48, right: 48, top: 54, bottom: 28 },
      legend: {
        type: "scroll",
        top: 2,
        textStyle: { color: theme.text, fontSize: 11 },
        pageIconColor: theme.accent,
        pageIconInactiveColor: theme.muted,
      },
      tooltip: {
        trigger: "axis",
        confine: true,
        backgroundColor: theme.surface,
        borderColor: theme.border,
        textStyle: { color: theme.text, fontSize: 12 },
        formatter: (items) => {
          if (!items?.length) return "";
          const idx = items[0].dataIndex;
          const item = history[idx];
          const r = item.row;
          const secondPart = m2Key ? ` · ${escapeHtml(m2Label)}: ${formatStat(m2Key, r[m2Key])}` : "";
          const cmpRow = cmpHistory.get(item.season);
          const cmpSecond = cmpRow && m2Key ? ` · ${escapeHtml(m2Label)}: ${formatStat(m2Key, cmpRow[m2Key])}` : "";
          const cmpNote = compareArr.length > 1 ? " (primary)" : "";
          const cmpPart = cmpRow
            ? `<br><span style="color:${theme.compare3}">vs ${escapeHtml(playerName(primaryCmp))}${cmpNote}: ${formatStat(m1Key, cmpRow[m1Key])}${cmpSecond}</span>`
            : "";
          const rawScore = seasonScores[idx];
          const scoreText = rawScore !== null ? rawScore.toFixed(1) : "—";
          return `
            <strong>${escapeHtml(item.season)}</strong> (${escapeHtml(clubNameOf(r))})<br>
            Mins: ${r.minutes ?? "—"} · Avg Rating: <strong>${escapeHtml(formatStat("avg_rating", r.avg_rating))}</strong><br>
            ${escapeHtml(m1Label)}: ${formatStat(m1Key, r[m1Key])}${secondPart}<br>
            ${escapeHtml(scoreLabel)}: <strong>${scoreText}</strong>${cmpPart}
          `;
        },
      },
      xAxis: {
        type: "category",
        data: xLabels,
        axisLabel: { color: theme.muted, fontSize: 11 },
        axisLine: { lineStyle: { color: theme.border } },
      },
      yAxis: [
        {
          type: "value",
          name: leftAxisName,
          nameGap: 12,
          nameTextStyle: { color: theme.muted, fontSize: 10 },
          axisLabel: { color: theme.muted, fontSize: 10 },
          splitLine: { lineStyle: { color: theme.gridLine } },
        },
        {
          type: "value",
          name: "Score",
          min: 0,
          max: 100,
          nameGap: 12,
          nameTextStyle: { color: theme.muted, fontSize: 10 },
          axisLabel: { color: theme.muted, fontSize: 10 },
          splitLine: { show: false },
        },
      ],
      series: [
        {
          name: m1Label,
          type: "line",
          yAxisIndex: 0,
          smooth: true,
          symbol: "circle",
          symbolSize: 7,
          itemStyle: { color: theme.accent },
          data: history.map((h) => numOrNull(h.row[m1Key])),
        },
        ...(m2Key
          ? [
              {
                name: m2Label,
                type: "line",
                yAxisIndex: 0,
                smooth: true,
                symbol: "rect",
                symbolSize: 6,
                itemStyle: { color: theme.compare },
                data: history.map((h) => numOrNull(h.row[m2Key])),
              },
            ]
          : []),
        ...(showCmpSeries
          ? [
              {
                name: `${playerName(primaryCmp)} (${m1Label})`,
                type: "line",
                yAxisIndex: 0,
                smooth: true,
                symbol: "diamond",
                symbolSize: 7,
                lineStyle: { color: theme.compare3, type: "dotted", width: 2 },
                itemStyle: { color: theme.compare3 },
                data: history.map((h) => {
                  const cr = cmpHistory.get(h.season);
                  return cr ? numOrNull(cr[m1Key]) : null;
                }),
              },
            ]
          : []),
        {
          name: scoreLabel,
          type: "line",
          yAxisIndex: 1,
          smooth: true,
          symbol: "triangle",
          symbolSize: 7,
          lineStyle: { color: theme.positive, type: "dashed", width: 2 },
          itemStyle: { color: theme.positive },
          data: seasonScores,
        },
      ],
    },
    { notMerge: true }
  );
}
