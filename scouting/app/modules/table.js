import { POS_LABELS } from "./constants.js";
import { activeDataset, els, saveColPrefs, seasonEndYear, state } from "./state.js";
import { toggleRowShortlist } from "./profile.js";
import { getActiveLeagueTarget, getMetricCatalog } from "./scoring.js";
import {
  clubImgUrl,
  clubNameOf,
  copyPlayerName,
  escapeHtml,
  formatMoney,
  formatPlayerValue,
  formatStat,
  normalizeSearchText,
  pctClass,
  personImgUrl,
  playerName,
  showToast,
} from "./utils.js";

const COPY_ICON_SVG = `<svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true"><rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>`;
const SHARED_SORTER_FIELDS = new Set([
  "name",
  "club",
  "age",
  "positions",
  "nation",
  "foot",
  "league",
  "minutes",
  "value",
  "wage",
  "contract_end",
  "release_clause",
  "injury_risk",
  "active_score",
  "proj_active_score",
]);
const colGroupByField = new Map();

function getTableViewportMode() {
  if (typeof window === "undefined") return "wide";
  if (window.innerWidth < 768) return "mobile";
  if (window.innerWidth < 960) return "compact";
  return "wide";
}

function syncSortableHeaderKeyboard(table) {
  if (!els.scoutingTable || !table) return;
  const sorters = new Map(table.getSorters().map((s) => [s.field, s.dir]));
  els.scoutingTable.querySelectorAll(".tabulator-col").forEach((colEl) => {
    const field = colEl.getAttribute("tabulator-field");
    if (!field || !colEl.classList.contains("tabulator-sortable")) {
      colEl.removeAttribute("tabindex");
      colEl.removeAttribute("aria-sort");
      return;
    }
    colEl.tabIndex = 0;
    const dir = sorters.get(field);
    colEl.setAttribute("aria-sort", dir === "asc" ? "ascending" : dir === "desc" ? "descending" : "none");
  });
}

export function updateCompareSelectedButton() {
  if (!els.btnCompareSelected || !els.compareSelectedCount) return;
  const count = state.selectedCompareUids.size;
  els.compareSelectedCount.textContent = String(count);
  els.btnCompareSelected.hidden = count < 1;
  els.btnCompareSelected.disabled = count < 2;
  els.btnCompareSelected.title =
    count === 1 ? "Select 1 more player to compare (max 4)" : "Compare selected players";
  let suffix = els.btnCompareSelected.querySelector(".compare-hint-suffix");
  if (!suffix && count === 1) {
    suffix = document.createElement("span");
    suffix.className = "compare-hint-suffix";
    els.btnCompareSelected.append(suffix);
  }
  if (suffix) {
    suffix.textContent = count === 1 ? " — pick 1 more" : "";
    suffix.hidden = count !== 1;
  }
  if (els.btnClearCompare) {
    els.btnClearCompare.hidden = count < 1;
  }
}

export function updateColumnChooserBadge() {
  if (!els.colChooserCount || !state.tabulatorTable) return;
  const cols = state.tabulatorTable.getColumns().filter((c) => c.getField() && c.getField() !== "name");
  const visibleCount = cols.filter((c) => c.isVisible()).length;
  els.colChooserCount.textContent = String(visibleCount);
  els.colChooserCount.hidden = visibleCount === 0;
}

export function buildTabulatorColumns(dataset) {
  const pos = dataset.position;
  const savedCols = state.colPrefs?.[pos] || {};
  const catalog = getMetricCatalog(dataset);
  const clubTag = state.meta?.club_short_name || "CLUB";
  const endYr = seasonEndYear();
  const hidePcts = Boolean(state.uiPrefs?.hidePctPills);

  const enabledExtraMetrics = (state.scoreConfig?.metrics || [])
    .filter((m) => m.enabled && !catalog.defaultKeys.has(m.key))
    .map((m) => catalog.byKey.get(m.key))
    .filter(Boolean);

  const isVisible = (field, defaultVis) =>
    Object.prototype.hasOwnProperty.call(savedCols, field) ? Boolean(savedCols[field]) : defaultVis;

  const vpMode = getTableViewportMode();
  const isMobile = vpMode === "mobile";
  const isCompact = vpMode === "compact";
  colGroupByField.clear();
  const cols = [
    {
      title: "Player",
      field: "name",
      frozen: !isMobile,
      width: isMobile ? 185 : isCompact ? 235 : 328,
      minWidth: isMobile ? 160 : isCompact ? 200 : 240,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      sorterParams: { alignEmptyValues: "bottom" },
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const savedEntry = state.shortlist[p.uid];
        const isSaved = Boolean(savedEntry);
        const noteTip = savedEntry?.note ? ` — Note: ${savedEntry.note}` : "";
        const starLabel = isSaved ? `Remove from shortlist${noteTip}` : "Add to shortlist";
        const isCompared = state.selectedCompareUids.has(p.uid);
        const badge = p.is_hull ? `<span class="hull-badge">${escapeHtml(clubTag)}</span>` : "";
        const copyLabel = p.name ? `Copy ${playerName(p)}` : "Copy player name";
        return `
          <div class="tab-player-cell">
            <input type="checkbox" class="row-compare-cb" data-uid="${escapeHtml(p.uid)}" ${
              isCompared ? "checked" : ""
            } title="Select for comparison" aria-label="Select ${escapeHtml(playerName(p))} for comparison">
            <button type="button" class="row-star-btn ${isSaved ? "is-saved" : ""}" data-uid="${escapeHtml(
          p.uid
        )}" aria-pressed="${isSaved}" title="${escapeHtml(starLabel)}" aria-label="${escapeHtml(starLabel)}">${
          isSaved ? "★" : "☆"
        }</button>
            <img class="tab-avatar" src="${personImgUrl(p)}" alt="" width="26" height="26" decoding="async">
            <button type="button" class="player-link">${escapeHtml(playerName(p))}</button>
            ${badge}
            <button type="button" class="row-copy-btn" title="${escapeHtml(copyLabel)}" aria-label="${escapeHtml(copyLabel)}" ${
              p.name ? "" : "disabled"
            }>${COPY_ICON_SVG}</button>
          </div>
        `;
      },
      cellClick: (e, cell) => {
        const cmpCb = e.target.closest(".row-compare-cb");
        if (cmpCb) {
          e.stopPropagation();
          const uid = cmpCb.dataset.uid;
          if (cmpCb.checked) {
            if (state.selectedCompareUids.size >= 4) {
              cmpCb.checked = false;
              showToast("Select up to 4 players to compare");
              return;
            }
            state.selectedCompareUids.add(uid);
          } else {
            state.selectedCompareUids.delete(uid);
          }
          updateCompareSelectedButton();
          return;
        }
        const starBtn = e.target.closest(".row-star-btn");
        if (starBtn) {
          e.stopPropagation();
          const hadFocus = document.activeElement === starBtn;
          const row = cell.getRow();
          const uid = row.getData()?.uid;
          toggleRowShortlist(row.getData());
          row.reformat();
          if (hadFocus && uid != null) {
            requestAnimationFrame(() => {
              const nextStar =
                state.tabulatorTable?.getRow?.(uid)?.getElement?.()?.querySelector?.(".row-star-btn") ||
                els.scoutingTable?.querySelector?.(`.row-star-btn[data-uid="${CSS.escape(String(uid))}"]`);
              nextStar?.focus?.();
            });
          }
          return;
        }
        const copyBtn = e.target.closest(".row-copy-btn");
        if (copyBtn) {
          e.stopPropagation();
          const player = cell.getRow().getData();
          copyPlayerName(player);
          if (player?.name) {
            copyBtn.classList.add("is-copied");
            copyBtn.innerHTML = `<span aria-hidden="true">✓</span>`;
            clearTimeout(copyBtn._copyTimer);
            copyBtn._copyTimer = setTimeout(() => {
              if (copyBtn.isConnected) {
                copyBtn.classList.remove("is-copied");
                copyBtn.innerHTML = COPY_ICON_SVG;
              }
            }, 1500);
          }
        }
      },
    },
    {
      title: "Club",
      field: "club",
      width: 205,
      minWidth: 140,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible("club", true),
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const cName = clubNameOf(p);
        const loanTag = p.on_loan ? `<span class="loan-badge" title="On loan${p.loan_parent ? ` from ${escapeHtml(p.loan_parent)}` : ""}">Loan</span>` : "";
        return `
          <div class="tab-club-cell">
            <img class="tab-crest" src="${clubImgUrl(p.club_img_id || p.club_uid, cName)}" alt="" width="20" height="20" decoding="async">
            <div class="tab-club-text">
              <span class="tab-club-name">${escapeHtml(cName)} ${loanTag}</span>
              <span class="tab-club-league">${escapeHtml(p.league || "")}</span>
            </div>
          </div>
        `;
      },
    },
    {
      title: "Age",
      field: "age",
      width: 68,
      sorter: "number",
      visible: isVisible("age", true),
      formatter: (cell) => cell.getValue() ?? "—",
    },
    {
      title: "Pos",
      field: "positions",
      width: 96,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      visible: isVisible("positions", true),
    },
    {
      title: "Nation",
      field: "nation",
      width: 112,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      visible: isVisible("nation", false),
      formatter: (cell) => escapeHtml(cell.getValue() || "Unknown"),
    },
    {
      title: "Foot",
      field: "foot",
      width: 78,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      visible: isVisible("foot", true),
    },
    {
      title: "League",
      field: "league",
      width: 150,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      visible: isVisible("league", false),
    },
    {
      title: "Mins",
      field: "minutes",
      width: 78,
      sorter: "number",
      visible: isVisible("minutes", true),
    },
    {
      title: "Value",
      field: "value",
      width: 96,
      sorter: "number",
      visible: isVisible("value", true),
      formatter: (cell) => formatPlayerValue(cell.getRow().getData()),
    },
    {
      title: "Wage/wk",
      field: "wage",
      width: 102,
      sorter: "number",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible("wage", true),
      formatter: (cell) => formatMoney(cell.getValue()),
    },
    {
      title: "Contract",
      field: "contract_end",
      width: 110,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      visible: isVisible("contract_end", true),
      formatter: (cell) => {
        const raw = cell.getValue();
        if (!raw) return "—";
        const yr = Number(String(raw).slice(0, 4));
        const exp = Number.isFinite(yr) && yr > 0 && yr <= endYr;
        return exp
          ? `<span class="contract-expiring" title="Expiring soon">${escapeHtml(raw)}</span>`
          : escapeHtml(raw);
      },
    },
    {
      title: "Release Clause",
      field: "release_clause",
      width: 132,
      sorter: "number",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible("release_clause", false),
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const fee = formatMoney(p.release_clause);
        if (fee === "—") return "—";
        const tag = p.clause_active_trigger
          ? ` <span class="contract-expiring" title="${escapeHtml(p.clause_active_trigger)}">!</span>`
          : p.bargain_clause
            ? ` <span class="pct-pill pct-elite" title="Below transfer value">↓</span>`
            : "";
        return `${escapeHtml(fee)}${tag}`;
      },
    },
    {
      title: "Injury Risk",
      field: "injury_risk",
      width: 100,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible("injury_risk", false),
      formatter: (cell) => {
        const risk = cell.getValue();
        if (!risk) return "—";
        const cls = risk === "High" ? "pct-low" : risk === "Moderate" ? "pct-mid" : "pct-good";
        return `<span class="pct-pill ${cls}">${escapeHtml(risk)}</span>`;
      },
    },
    {
      title: "Traits",
      field: "traits",
      width: 180,
      hozAlign: "left",
      headerHozAlign: "left",
      sorter: "string",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible("traits", false),
      formatter: (cell) => {
        const raw = String(cell.getValue() || "");
        if (!raw) return "—";
        return escapeHtml(raw.split(";").filter(Boolean).join(", "));
      },
    },
    {
      title: "Role Score",
      field: "active_score",
      width: 112,
      sorter: "number",
      sorterParams: { alignEmptyValues: "bottom" },
      cssClass: "score-cell",
      visible: isVisible("active_score", true),
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const raw = cell.getValue();
        if (raw === null || raw === undefined || raw === "" || !Number.isFinite(Number(raw))) {
          return `<span class="pct-pill pct-mid is-unavailable" title="Unavailable">—</span>`;
        }
        const val = Number(raw);
        const quickMeTip =
          p.tracking_reliable === false
            ? ' title="Partial Quick-ME (untracked stats omitted from role score)"'
            : "";
        return `<span class="pct-pill ${pctClass(Math.round(val))}"${quickMeTip}>${val.toFixed(1)}</span>`;
      },
    },
    {
      title: "Proj League",
      field: "proj_active_score",
      width: 136,
      minWidth: 124,
      sorter: "number",
      sorterParams: { alignEmptyValues: "bottom" },
      cssClass: "score-cell",
      headerTooltip: () => {
        const t = getActiveLeagueTarget(state.meta);
        return `Active Role Score projected to ${t.league || "your managed club's league"}${t.rep ? ` (Rep ${Math.round(t.rep)})` : ""}.`;
      },
      visible: isVisible("proj_active_score", true),
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const raw = cell.getValue();
        if (raw === null || raw === undefined || raw === "" || !Number.isFinite(Number(raw))) {
          const unavailTip =
            p.league_tier === "free_agent"
              ? "Projection unavailable (Free Agent)"
              : p.league_tier === "reserves"
                ? "Projection unavailable (Reserves / youth tier)"
                : "Projection unavailable (missing league tier reputation)";
          return `<span class="pct-pill pct-mid is-unavailable" title="${escapeHtml(unavailTip)}">—</span>`;
        }
        const val = Number(raw);
        const delta = p.proj_active_delta;
        const deltaNum = delta !== null && delta !== undefined && Number.isFinite(Number(delta)) ? Number(delta) : 0;
        const targetLg = p.proj_active_target || getActiveLeagueTarget(state.meta).league || "your league";
        const isProxy = p.proj_active_is_proxy ?? p.league_tier === "other";
        const isSameLeague = Boolean(p.proj_active_is_same_league ?? (deltaNum === 0 && !isProxy && p.league === targetLg));
        const effRep = p.proj_active_eff_rep ?? p.league_rep_proxy;
        const inferredLg = p.proj_active_inferred_league ?? p.inferred_league;
        const deltaStr = isSameLeague
          ? "Same league"
          : deltaNum === 0
            ? "0.0 vs current"
            : `${deltaNum > 0 ? "+" : ""}${deltaNum.toFixed(1)} vs current`;
        const hintParts = [];
        if (isProxy) {
          hintParts.push(
            `Proxy Tier${effRep != null ? ` Est. ~${Math.round(Number(effRep))}` : ""}${inferredLg ? ` (${inferredLg})` : ""}`
          );
        }
        if (p.tracking_reliable === false || p.proj_active_tracking_reliable === false) {
          hintParts.push("Partial Quick-ME (untracked stats omitted)");
        }
        const tip = `Projected in ${targetLg}: ${val.toFixed(1)} (${deltaStr})${hintParts.length ? ` · ${hintParts.join(" · ")}` : ""}`;
        let deltaHtml = "";
        if (deltaNum !== 0) {
          const cls = deltaNum > 0 ? "is-pos" : "is-neg";
          deltaHtml = ` <small class="proj-delta ${cls}">${deltaNum > 0 ? "+" : ""}${deltaNum.toFixed(1)}</small>`;
        } else if (isSameLeague) {
          deltaHtml = ` <small class="proj-delta is-flat" aria-label="Same league">=</small>`;
        } else {
          deltaHtml = ` <small class="proj-delta is-flat">0.0</small>`;
        }
        const proxyTag = isProxy
          ? ` <small class="proj-proxy-tag" title="${escapeHtml(hintParts.join(" · "))}" aria-label="Estimated proxy tier">~</small>`
          : "";
        return `<span class="pct-pill ${pctClass(Math.round(val))}" title="${escapeHtml(tip)}">${val.toFixed(1)}</span>${proxyTag}${deltaHtml}`;
      },
    },
  ];

  const metricSeen = new Set();
  const metricColDefs = [];
  for (const m of dataset.metrics || []) {
    metricSeen.add(m.key);
    metricColDefs.push({ meta: m, defaultVis: true, group: "Position Defaults" });
  }
  for (const m of enabledExtraMetrics) {
    if (metricSeen.has(m.key)) continue;
    metricSeen.add(m.key);
    metricColDefs.push({ meta: m, defaultVis: true, group: "Position Defaults" });
  }
  if (!metricSeen.has("avg_rating") && catalog.byKey.has("avg_rating")) {
    metricSeen.add("avg_rating");
    metricColDefs.push({ meta: catalog.byKey.get("avg_rating"), defaultVis: false, group: "Catalog Metrics" });
  }
  for (const m of catalog.list) {
    if (metricSeen.has(m.key) || m.key === "minutes") continue;
    if (!isVisible(m.key, false)) continue;
    metricSeen.add(m.key);
    metricColDefs.push({ meta: m, defaultVis: false, group: "Catalog Metrics" });
  }

  for (const { meta, defaultVis, group } of metricColDefs) {
    colGroupByField.set(meta.key, group);
    cols.push({
      title: meta.label,
      field: meta.key,
      width: 128,
      minWidth: 100,
      sorter: "number",
      sorterParams: { alignEmptyValues: "bottom" },
      visible: isVisible(meta.key, defaultVis),
      formatter: (cell) => {
        const p = cell.getRow().getData();
        const val = p[meta.key];
        const formatted = formatStat(meta.key, val);
        const pct = p.active_pcts?.[meta.key];
        if (formatted === "—") {
          return `<span class="metric-cell-wrap is-unavailable" title="Unavailable">${formatted}</span>`;
        }
        const pctHtml = !hidePcts
          ? pct === null || pct === undefined
            ? ` <span class="pct-pill pct-mid is-unavailable" title="Percentile unavailable">—</span>`
            : ` <span class="pct-pill ${pctClass(pct)}">${pct}</span>`
          : "";
        return `<span class="metric-cell-wrap">${formatted}${pctHtml}</span>`;
      },
    });
  }

  const visSig = metricColDefs
    .filter((c) => isVisible(c.meta.key, c.defaultVis))
    .map((c) => c.meta.key)
    .join("|");
  return { cols, colSig: `${visSig}::${hidePcts ? "nopct" : "pct"}::${vpMode}` };
}

function populateEmptyPlaceholder(wrap) {
  wrap.innerHTML = "";
  const msg = document.createElement("p");
  msg.className = "table-empty-msg";
  msg.textContent =
    state.filtered.length === 0 && els.tableCountNote?.textContent
      ? els.tableCountNote.textContent
      : "No matching players found.";
  wrap.append(msg);

  const actions = document.createElement("div");
  actions.className = "table-empty-actions";

  if (els.btnClearDefaults && !els.btnClearDefaults.hidden) {
    const relaxBtn = document.createElement("button");
    relaxBtn.type = "button";
    relaxBtn.className = "btn secondary btn-compact";
    relaxBtn.dataset.emptyAction = "relax-defaults";
    relaxBtn.textContent = "Relax Default Caps";
    relaxBtn.addEventListener("click", () => {
      els.btnClearDefaults.click();
      requestAnimationFrame(() => {
        if (state.filtered.length > 0) {
          (!els.filterGrid?.hidden && els.search ? els.search : els.btnToggleFilters)?.focus?.();
        } else {
          const resetInPlaceholder = els.scoutingTable?.querySelector('[data-empty-action="reset-filters"]');
          (resetInPlaceholder || (!els.filterGrid?.hidden && els.search ? els.search : els.btnToggleFilters))?.focus?.();
        }
      });
    });
    actions.append(relaxBtn);
  }

  if (els.btnResetFilters) {
    const resetBtn = document.createElement("button");
    resetBtn.type = "button";
    resetBtn.className = "btn secondary btn-compact";
    resetBtn.dataset.emptyAction = "reset-filters";
    resetBtn.textContent = "Reset Filters";
    resetBtn.addEventListener("click", () => {
      els.btnResetFilters.click();
    });
    actions.append(resetBtn);
  }

  wrap.append(actions);
  return wrap;
}

function buildEmptyPlaceholder() {
  const wrap = document.createElement("div");
  wrap.className = "tabulator-placeholder-contents table-empty-placeholder";
  return populateEmptyPlaceholder(wrap);
}

function syncEmptyPlaceholder() {
  const existing = els.scoutingTable?.querySelector(".table-empty-placeholder");
  if (existing) populateEmptyPlaceholder(existing);
}

function syncSortStatusPill(table, sorters) {
  if (!els.tableCountNote?.parentElement) return;
  let pill = document.getElementById("table-sort-pill");
  if (!pill) {
    pill = document.createElement("p");
    pill.id = "table-sort-pill";
    pill.className = "subtitle table-sort-pill";
    pill.hidden = true;
    els.tableCountNote.insertAdjacentElement("afterend", pill);
  }
  const active = Array.isArray(sorters) ? sorters : table?.getSorters?.() || [];
  const isProjSorted = active.length === 1 && active[0].field === "proj_active_score" && active[0].dir === "desc";
  if (els.btnRankProj) {
    els.btnRankProj.setAttribute("aria-pressed", String(isProjSorted));
    els.btnRankProj.textContent = isProjSorted ? "Ranked by Proj" : "Rank by Proj";
  }
  const isDefault = active.length === 1 && active[0].field === "active_score" && active[0].dir === "desc";
  if (!active.length || isDefault) {
    pill.hidden = true;
    pill.textContent = "";
    return;
  }
  const desc = active
    .map((s) => `${s.column?.getDefinition?.().title || s.field} (${s.dir})`)
    .join(", ");
  pill.innerHTML = "";
  const label = document.createElement("span");
  label.textContent = `Sorted by: ${desc}`;
  const resetBtn = document.createElement("button");
  resetBtn.type = "button";
  resetBtn.id = "btn-reset-sort";
  resetBtn.className = "btn-link";
  resetBtn.textContent = "Reset to Role Score";
  resetBtn.addEventListener("click", () => {
    const dataset = activeDataset();
    if (dataset) {
      const pos = dataset.position;
      if (state.colPrefs?.[pos]?.active_score === false) {
        state.colPrefs[pos].active_score = true;
        saveColPrefs();
      }
    }
    table.showColumn("active_score");
    updateColumnChooserBadge();
    table.setSort([{ column: "active_score", dir: "desc" }]);
    requestAnimationFrame(() => {
      syncSortableHeaderKeyboard(table);
      els.scoutingTable?.querySelector('.tabulator-col[tabulator-field="active_score"]')?.focus?.();
    });
  });
  pill.append(label, resetBtn);
  pill.hidden = false;
}

function restoreTableSorters(table, prevSorters, posChanged) {
  const visibleFields = new Set(
    table.getColumns().filter((c) => c.getField() && c.isVisible()).map((c) => c.getField())
  );
  if (prevSorters?.length) {
    const valid = prevSorters.filter(
      (s) => visibleFields.has(s.column) && (!posChanged || SHARED_SORTER_FIELDS.has(s.column))
    );
    if (valid.length) {
      table.setSort(valid);
      return;
    }
  }
  if (visibleFields.has("active_score")) {
    table.setSort([{ column: "active_score", dir: "desc" }]);
  }
}

async function tableSetColumnsAndData(cols, rows, posChanged) {
  const table = state.tabulatorTable;
  if (!table) return;
  const prevSorters = table
    .getSorters()
    .filter((s) => s.field)
    .map((s) => ({ column: s.field, dir: s.dir }));
  table.setColumns(cols);
  await table.replaceData(rows);
  restoreTableSorters(table, prevSorters, posChanged);
  requestAnimationFrame(() => syncSortableHeaderKeyboard(table));
}

export function getTableHeight() {
  return state.uiPrefs?.tableExpanded ? "clamp(620px, 84vh, 1300px)" : "clamp(420px, 74vh, 860px)";
}

export async function initOrUpdateTable(dataset, rows, onRowClick) {
  if (!window.Tabulator) return;
  const seq = ++state.tableUpdateSeq;
  const { cols, colSig } = buildTabulatorColumns(dataset);

  if (!state.tabulatorTable) {
    const table = new window.Tabulator(els.scoutingTable, {
      data: rows,
      index: "uid",
      height: getTableHeight(),
      renderVertical: "virtual",
      renderVerticalBuffer: 120,
      rowHeight: 46,
      layout: "fitDataFill",
      sortMode: "local",
      columnHeaderSortMulti: true,
      headerSortClickElement: "header",
      placeholder: () => buildEmptyPlaceholder(),
      columnDefaults: {
        resizable: true,
        headerWordWrap: true,
        headerTooltip: true,
        headerSortStartingDir: "desc",
        hozAlign: "right",
        headerHozAlign: "right",
        sorterParams: { alignEmptyValues: "bottom" },
      },
      initialSort: [{ column: "active_score", dir: "desc" }],
      rowFormatter: (row) => {
        const el = row.getElement();
        el.classList.toggle("is-hull", Boolean(row.getData().is_hull));
      },
      columns: cols,
    });

    state.tabulatorTable = table;
    state.lastTablePos = dataset.position;
    state.lastTableColSig = colSig;

    state.tabulatorBuiltPromise = table.initialized
      ? Promise.resolve()
      : new Promise((resolve) => {
          table.on("tableBuilt", () => {
            state.tabulatorBuilt = true;
            resolve();
          });
        });

    table.on("rowClick", (e, row) => {
      if (e.target.closest(".row-star-btn, .row-copy-btn, .row-compare-cb")) return;
      const ds = activeDataset();
      if (ds && onRowClick) onRowClick(row.getData(), ds);
    });

    table.on("dataSorted", (sorters) => {
      syncSortableHeaderKeyboard(table);
      syncSortStatusPill(table, sorters);
      if (!sorters?.length) return;
      const desc = sorters
        .map((s) => `${s.column?.getDefinition?.().title || s.field} ${s.dir}`)
        .join(", ");
      els.sortStatus.textContent = `Sorted by ${desc}, ${state.filtered.length} rows`;
    });

    if (!state.tableHeaderKeyWired && els.scoutingTable) {
      state.tableHeaderKeyWired = true;
      els.scoutingTable.addEventListener("keydown", (ev) => {
        if (ev.key !== "Enter" && ev.key !== " ") return;
        const colEl = ev.target.closest?.(".tabulator-col.tabulator-sortable");
        if (!colEl || ev.target.closest(".tabulator-col-resize-handle")) return;
        if (ev.target !== colEl && !colEl.contains(ev.target)) return;
        ev.preventDefault();
        colEl.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, shiftKey: ev.shiftKey }));
        requestAnimationFrame(() => {
          const field = colEl.getAttribute("tabulator-field");
          if (field) {
            els.scoutingTable.querySelector(`.tabulator-col[tabulator-field="${CSS.escape(field)}"]`)?.focus();
          }
        });
      });
    }

    if (!state.tableResizeWired && typeof window !== "undefined") {
      state.tableResizeWired = true;
      let lastMode = getTableViewportMode();
      window.addEventListener("resize", () => {
        const nowMode = getTableViewportMode();
        if (nowMode === lastMode) return;
        lastMode = nowMode;
        const ds = activeDataset();
        if (ds && state.tabulatorTable) {
          initOrUpdateTable(ds, state.filtered, onRowClick);
        }
      });
    }

    await state.tabulatorBuiltPromise;
    syncSortableHeaderKeyboard(table);
    syncSortStatusPill(table, table.getSorters());
  } else {
    await state.tabulatorBuiltPromise;
    if (seq !== state.tableUpdateSeq) return;

    const posChanged = state.lastTablePos !== dataset.position;
    const sigChanged = state.lastTableColSig !== colSig;
    if (posChanged || sigChanged) {
      state.lastTablePos = dataset.position;
      state.lastTableColSig = colSig;
      await tableSetColumnsAndData(cols, rows, posChanged);
    } else {
      await state.tabulatorTable.replaceData(rows);
    }
    syncSortStatusPill(state.tabulatorTable, state.tabulatorTable.getSorters());
  }

  if (seq === state.tableUpdateSeq) {
    els.tableCaption.textContent = `${POS_LABELS[dataset.position]} — Showing all ${rows.length.toLocaleString()} matching players`;
    updateColumnChooserBadge();
    if (rows.length === 0) {
      syncEmptyPlaceholder();
    }
  }
}

export function renderColumnChooser(onColumnsChanged = null) {
  const table = state.tabulatorTable;
  const dataset = activeDataset();
  if (!table || !dataset) return;
  const pos = dataset.position;
  const catalog = getMetricCatalog(dataset);
  const savedCols = state.colPrefs?.[pos] || {};

  const cols = table.getColumns().filter((c) => c.getField() && c.getField() !== "name");
  const sortedFields = new Set(table.getSorters().map((s) => s.field).filter(Boolean));
  const seenFields = new Set(cols.map((c) => c.getField()));
  const groups = [
    { title: "Player & Contract", items: [] },
    { title: "Position Defaults", items: [] },
    { title: "Catalog Metrics", items: [] },
  ];
  for (const c of cols) {
    const def = c.getDefinition();
    const field = c.getField();
    const grpTitle = colGroupByField.get(field) || "Player & Contract";
    const grp = groups.find((g) => g.title === grpTitle) || groups[0];
    grp.items.push({
      title: def.title || field,
      field,
      visible: c.isVisible(),
      inTable: true,
      isSorted: sortedFields.has(field),
    });
  }
  for (const m of catalog.list) {
    if (seenFields.has(m.key) || m.key === "minutes") continue;
    seenFields.add(m.key);
    groups[2].items.push({
      title: m.label,
      field: m.key,
      visible: Boolean(savedCols[m.key]),
      inTable: false,
      isSorted: sortedFields.has(m.key),
    });
  }

  els.columnChooserPopover.innerHTML = `
    <div class="popover-search-wrap">
      <input type="search" class="popover-search" id="col-chooser-search" placeholder="Search columns..." aria-label="Search table columns">
      <button type="button" id="col-chooser-search-clear" class="search-clear-btn popover-search-clear" aria-label="Clear search" hidden>×</button>
    </div>
    <div class="popover-actions">
      <span class="popover-hint">Visible Columns (${pos})</span>
      <div class="popover-action-btns">
        <button type="button" class="btn-link" id="btn-reset-cols">Reset Defaults</button>
        <button type="button" class="btn-link" popovertarget="column-chooser-popover" popovertargetaction="hide">Done</button>
      </div>
    </div>
    <div class="column-chooser-list" id="column-chooser-list">
      ${groups
        .filter((g) => g.items.length)
        .map(
          (g) => `
          <div class="col-group-heading" data-col-group="${escapeHtml(g.title)}">${escapeHtml(g.title)}</div>
          ${g.items
            .map(
              (item) => `
              <label class="column-chooser-item" data-col-title="${escapeHtml(
                normalizeSearchText(item.title)
              )}" ${item.isSorted ? 'title="Currently sorting table — reset or change sort before hiding"' : ""}>
                <input type="checkbox" data-col-field="${escapeHtml(item.field)}" data-in-table="${item.inTable ? "1" : "0"}" ${item.visible ? "checked" : ""} ${item.isSorted ? "disabled" : ""}>
                <span>${escapeHtml(item.title)}${item.isSorted ? ' <small class="col-sorted-tag">(sorted)</small>' : ""}</span>
              </label>
            `
            )
            .join("")}
        `
        )
        .join("")}
    </div>
  `;

  const searchInp = document.getElementById("col-chooser-search");
  const clearSearchBtn = document.getElementById("col-chooser-search-clear");
  const listEl = document.getElementById("column-chooser-list");
  if (searchInp && listEl) {
    const applyColFilter = () => {
      if (clearSearchBtn) clearSearchBtn.hidden = !searchInp.value;
      const q = normalizeSearchText(searchInp.value);
      listEl.querySelectorAll(".column-chooser-item").forEach((lbl) => {
        lbl.hidden = Boolean(q && !lbl.dataset.colTitle?.includes(q));
      });
      listEl.querySelectorAll(".col-group-heading").forEach((hdr) => {
        let next = hdr.nextElementSibling;
        let anyVis = false;
        while (next && !next.classList.contains("col-group-heading")) {
          if (!next.hidden) {
            anyVis = true;
            break;
          }
          next = next.nextElementSibling;
        }
        hdr.hidden = !anyVis;
      });
    };
    searchInp.addEventListener("input", applyColFilter);
    clearSearchBtn?.addEventListener("click", () => {
      searchInp.value = "";
      applyColFilter();
      searchInp.focus();
    });
  }

  els.columnChooserPopover.querySelectorAll("input[data-col-field]").forEach((cb) => {
    cb.addEventListener("change", () => {
      const field = cb.dataset.colField;
      if (!state.colPrefs[pos]) state.colPrefs[pos] = {};
      state.colPrefs[pos][field] = cb.checked;
      saveColPrefs();
      if (cb.dataset.inTable === "1") {
        if (cb.checked) table.showColumn(field);
        else table.hideColumn(field);
        updateColumnChooserBadge();
        requestAnimationFrame(() => syncSortableHeaderKeyboard(table));
        const needsPctCompute =
          cb.checked &&
          catalog.byKey.has(field) &&
          state.filtered.length > 0 &&
          !Object.prototype.hasOwnProperty.call(state.filtered[0]?.active_pcts || {}, field);
        if (needsPctCompute && onColumnsChanged) onColumnsChanged();
      } else if (onColumnsChanged) {
        onColumnsChanged();
        cb.dataset.inTable = "1";
      }
    });
  });

  const resetBtn = document.getElementById("btn-reset-cols");
  if (resetBtn) {
    resetBtn.addEventListener("click", () => {
      const prevQuery = document.getElementById("col-chooser-search")?.value || "";
      const prevScroll = document.getElementById("column-chooser-list")?.scrollTop || 0;
      const prevSorters = table.getSorters().filter((s) => s.field).map((s) => ({ column: s.field, dir: s.dir }));
      delete state.colPrefs[pos];
      saveColPrefs();
      const { cols: defaultCols, colSig } = buildTabulatorColumns(dataset);
      state.lastTableColSig = colSig;
      table.setColumns(defaultCols);
      restoreTableSorters(table, prevSorters, false);
      requestAnimationFrame(() => syncSortableHeaderKeyboard(table));
      updateColumnChooserBadge();
      renderColumnChooser(onColumnsChanged);
      const nextSearch = document.getElementById("col-chooser-search");
      if (nextSearch && prevQuery) {
        nextSearch.value = prevQuery;
        nextSearch.dispatchEvent(new Event("input"));
      }
      const nextList = document.getElementById("column-chooser-list");
      if (nextList) nextList.scrollTop = prevScroll;
      document.getElementById("btn-reset-cols")?.focus();
      showToast("Table columns reset to default");
    });
  }
}
