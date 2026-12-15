import { els, state } from "./state.js";

export function escapeHtml(str) {
  return String(str ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}

export function playerName(p) {
  return p?.name || `Player #${p?.uid ?? "?"}`;
}

export async function copyPlayerName(player, button = null) {
  if (!player?.name) return;
  try {
    await navigator.clipboard.writeText(player.name);
    showToast(`Copied "${player.name}"`);
    if (button) {
      const prev = button.textContent;
      button.textContent = "Copied!";
      clearTimeout(button._copyTimer);
      button._copyTimer = setTimeout(() => {
        if (button.isConnected) button.textContent = prev;
      }, 1500);
    }
  } catch {
    showToast("Copy failed");
  }
}

export function clubNameOf(p) {
  return p?.club || "Free Agent";
}

export function clubKeyOf(p) {
  return p?.club_uid ? String(p.club_uid) : `name:${clubNameOf(p)}`;
}

export function personImgUrl(p) {
  const id = p.img_id || p.uid || "";
  const name = playerName(p);
  const gen = Number(state.graphicsGeneration) || 0;
  const gParam = gen > 0 ? `&g=${gen}` : "";
  return `/api/img/person/${encodeURIComponent(id)}?name=${encodeURIComponent(name)}${gParam}`;
}

export function clubImgUrl(id, name) {
  const gen = Number(state.graphicsGeneration) || 0;
  const gParam = gen > 0 ? `&g=${gen}` : "";
  return `/api/img/club/${encodeURIComponent(id || "")}?name=${encodeURIComponent(name || "Club")}${gParam}`;
}

export function formatMoney(val) {
  if (val === null || val === undefined || val === "") return "—";
  const num = Number(val);
  if (!Number.isFinite(num)) return "—";
  if (num >= 1_000_000) return `£${(num / 1_000_000).toFixed(1)}M`;
  if (num >= 1_000) return `£${Math.round(num / 1_000)}k`;
  return `£${Math.round(num)}`;
}

/** Convert height in cm to feet and inches (e.g. 180 -> 5'11"). */
export function formatHeightFeet(heightCm) {
  if (heightCm === null || heightCm === undefined || heightCm === "") return "—";
  const cm = Number(heightCm);
  if (!Number.isFinite(cm) || cm <= 0) return "—";
  const totalInches = Math.round(cm / 2.54);
  const feet = Math.floor(totalInches / 12);
  const inches = totalInches % 12;
  return `${feet}'${inches}"`;
}

export function formatPlayerValue(player) {
  const formatted = formatMoney(player?.value);
  if (formatted !== "—") return formatted;
  return player?.value_state === "placeholder" ? "Undisclosed" : "—";
}

const INTEGER_STAT_KEYS = new Set([
  "goals",
  "assists",
  "apps",
  "starts",
  "minutes",
  "career_seasons",
  "injuries_total",
  "injuries_major",
  "injuries_12m",
  "injuries_match",
  "injuries_training",
  "cont_minutes",
  "intl_minutes",
  "league_avg_rep",
  "age_peer_score",
]);

const SIGNED_DELTA_KEYS = new Set([
  "npg_minus_npxg_p90",
  "a_minus_xa_p90",
  "net_poss_p90",
  "net_fouls_p90",
  "yoy_rating_delta",
  "yoy_npxg_xa_delta",
  "home_away_diff",
  "proj_league_delta",
  "value_efficiency",
  "wage_efficiency",
]);

const ONE_DECIMAL_KEYS = new Set([
  "mins_per_app",
  "proj_league_score",
  "proj_league_delta",
  "strength_adj_score",
  "score_within_lg",
  "value_efficiency",
  "wage_efficiency",
  "club_tenure_yrs",
]);

export function formatStat(key, val) {
  if (val === null || val === undefined || val === "") return "—";
  const num = Number(val);
  if (!Number.isFinite(num)) return "—";
  if (key.endsWith("_pct") || key === "save_pct" || key === "clean_sheet_pct") {
    return `${num.toFixed(1)}%`;
  }
  if (INTEGER_STAT_KEYS.has(key)) {
    return String(Math.round(num));
  }
  const decimals = ONE_DECIMAL_KEYS.has(key) ? 1 : 2;
  if (SIGNED_DELTA_KEYS.has(key) && num > 0) {
    return `+${num.toFixed(decimals)}`;
  }
  return num.toFixed(decimals);
}

export function pctClass(pct) {
  if (pct >= 85) return "pct-elite";
  if (pct >= 65) return "pct-good";
  if (pct >= 35) return "pct-mid";
  return "pct-low";
}

export function showToast(message, options = null) {
  if (!els.toastRegion || !message) return;
  const openDialogs = [...document.querySelectorAll("dialog[open]")];
  const host = openDialogs.length ? openDialogs[openDialogs.length - 1] : document.body;
  if (els.toastRegion.parentElement !== host) {
    try {
      if (els.toastRegion.matches(":popover-open")) els.toastRegion.hidePopover();
    } catch {
      // Ignore popover support differences
    }
    host.append(els.toastRegion);
  }
  while (els.toastRegion.children.length >= 3) {
    els.toastRegion.firstElementChild.remove();
  }
  const item = document.createElement("div");
  item.className = "toast-item";
  item.setAttribute("role", "status");
  item.setAttribute("aria-live", "polite");
  item.setAttribute("aria-atomic", "true");
  const textSpan = document.createElement("span");
  textSpan.className = "toast-message";
  textSpan.textContent = message;
  item.append(textSpan);

  let remaining = options?.duration ?? (options?.onAction ? 8000 : 3000);
  let startedAt = Date.now();
  let timer = null;

  const dismiss = () => {
    clearTimeout(timer);
    item.remove();
    if (!els.toastRegion.children.length) {
      els.toastRegion.classList.remove("is-fallback");
      try {
        if (els.toastRegion.matches(":popover-open")) els.toastRegion.hidePopover();
      } catch {
        // Ignore popover support differences
      }
    }
  };

  if (options?.actionLabel && typeof options?.onAction === "function") {
    const actionBtn = document.createElement("button");
    actionBtn.type = "button";
    actionBtn.className = "btn-link toast-action-btn";
    actionBtn.textContent = options.actionLabel;
    actionBtn.addEventListener("click", () => {
      dismiss();
      options.onAction();
    });
    item.append(actionBtn);
  }

  const closeBtn = document.createElement("button");
  closeBtn.type = "button";
  closeBtn.className = "toast-close";
  closeBtn.setAttribute("aria-label", "Dismiss notification");
  closeBtn.textContent = "×";
  closeBtn.addEventListener("click", dismiss);
  item.append(closeBtn);

  const schedule = () => {
    startedAt = Date.now();
    clearTimeout(timer);
    timer = setTimeout(dismiss, remaining);
  };
  const pause = () => {
    clearTimeout(timer);
    remaining = Math.max(400, remaining - (Date.now() - startedAt));
  };

  item.addEventListener("mouseenter", pause);
  item.addEventListener("mouseleave", schedule);
  item.addEventListener("focusin", pause);
  item.addEventListener("focusout", schedule);
  els.toastRegion.append(item);
  try {
    if (typeof els.toastRegion.showPopover === "function") {
      if (els.toastRegion.matches(":popover-open")) els.toastRegion.hidePopover();
      els.toastRegion.showPopover();
      els.toastRegion.classList.remove("is-fallback");
    } else {
      els.toastRegion.classList.add("is-fallback");
    }
  } catch {
    els.toastRegion.classList.add("is-fallback");
  }
  schedule();
}

export function enableLightDismissFallback(dialog) {
  if ("closedBy" in HTMLDialogElement.prototype) return;
  dialog.addEventListener("click", (event) => {
    if (event.target !== dialog) return;
    const rect = dialog.getBoundingClientRect();
    const inside =
      rect.top <= event.clientY &&
      event.clientY <= rect.top + rect.height &&
      rect.left <= event.clientX &&
      event.clientX <= rect.left + rect.width;
    if (!inside) dialog.close();
  });
}

export function isDarkColorScheme() {
  const meta = document.querySelector('meta[name="color-scheme"]')?.content;
  if (meta === "dark") return true;
  if (meta === "light") return false;
  return window.matchMedia("(prefers-color-scheme: dark)").matches;
}

export function getThemeColors() {
  const cs = getComputedStyle(document.documentElement);
  const isDark = isDarkColorScheme();
  const mode = isDark ? "dark" : "light";
  const read = (prop) => cs.getPropertyValue(`--${prop}-${mode}`).trim();
  const readCompare = (prop, fallback) =>
    read(prop) || cs.getPropertyValue(`--${prop}`).trim() || fallback;
  return {
    surface: read("surface"),
    border: read("border"),
    text: read("text"),
    muted: read("muted"),
    accent: read("accent"),
    compare: read("compare"),
    compare2: readCompare("compare-2", isDark ? "#4ade80" : "#15803d"),
    compare3: readCompare("compare-3", isDark ? "#c084fc" : "#7e22ce"),
    positive: isDark ? "#4ade80" : "#16a34a",
    poolDot: read("pool-dot"),
    gridLine: isDark ? "rgba(154, 166, 181, 0.16)" : "rgba(82, 93, 109, 0.15)",
    quadrantFill: isDark ? "rgba(245, 158, 11, 0.08)" : "rgba(196, 107, 0, 0.07)",
  };
}

export function normalizeSearchText(value) {
  return String(value ?? "").normalize("NFD").replace(/\p{M}/gu, "").toLowerCase().trim();
}

export function parsePlayerPositions(posStr) {
  return String(posStr ?? "")
    .split(";")
    .map((s) => {
      const t = s.trim();
      return t === "STC" ? "ST" : t;
    })
    .filter(Boolean);
}

const CSV_FIELD_LABELS = {
  name: "Player",
  club: "Club",
  league: "League",
  nation: "Nation",
  foot: "Foot",
  age: "Age",
  positions: "Pos",
  pos_group: "Position Group",
  minutes: "Mins",
  apps: "Apps",
  value: "Value",
  wage: "Wage/wk",
  contract_end: "Contract",
  release_clause: "Release Clause",
  clause_active_trigger: "Clause Trigger",
  injury_risk: "Injury Risk",
  traits: "Traits",
  hg_nations: "Home-Grown",
  second_nations: "Second Nations",
  avg_rating: "Avg Rating",
  active_score: "Role Score",
  proj_active_score: "Proj League",
  note: "Note",
};

export function resolveCsvHeaderLabel(field, dataset = null, headerLabels = null) {
  if (headerLabels && headerLabels[field]) return headerLabels[field];
  const metric = (dataset?.all_metrics || dataset?.metrics || []).find((m) => m.key === field);
  return metric?.label || CSV_FIELD_LABELS[field] || field;
}

export function downloadCsv(rows, filename, dataset, visibleFields = null, headerLabels = null) {
  if (!rows.length) {
    showToast("No matching players to export");
    return;
  }
  const cols = visibleFields?.length
    ? visibleFields
    : [
        "name",
        "club",
        "league",
        "nation",
        "foot",
        "age",
        "positions",
        "minutes",
        "apps",
        "value",
        "wage",
        "contract_end",
        "avg_rating",
        "active_score",
        "proj_active_score",
        ...(dataset.metrics || []).map((m) => m.key),
      ];
  const escapeCsv = (v) => {
    const s = String(v ?? "");
    return s.includes(",") || s.includes('"') || s.includes("\n") ? `"${s.replaceAll('"', '""')}"` : s;
  };
  const headerNames = cols.map((c) => resolveCsvHeaderLabel(c, dataset, headerLabels));
  const lines = [
    headerNames.map(escapeCsv).join(","),
    ...rows.map((r) => cols.map((c) => escapeCsv(r[c])).join(",")),
  ];
  const blob = new Blob([lines.join("\n")], { type: "text/csv;charset=utf-8" });
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
  showToast(`Exported ${rows.length} rows to CSV`);
}
