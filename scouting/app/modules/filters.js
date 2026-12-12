import {
  CLUB_PAGE_SIZE,
  DEFAULT_AXES,
  DEFAULT_FILTERS,
  FOOT_OPTIONS,
  LAST_VIEW_KEY,
  MIN_FILTERS,
  POSITION_TOKENS,
  STATUS_OPTIONS,
  collator,
} from "./constants.js";
import { activeDataset, els, FACETS, saveLastView, saveSavedViews, seasonEndYear, state } from "./state.js";
import { buildScoreConfigFromRole, datasetHasClubReputation, getMetricCatalog, refreshRoleSelectOptions } from "./scoring.js";
import { syncScatterPresetSelect } from "./charts.js";
import {
  clubImgUrl,
  clubKeyOf,
  clubNameOf,
  escapeHtml,
  formatMoney,
  normalizeSearchText,
  parsePlayerPositions,
  showToast,
} from "./utils.js";

export function playerHasStatus(p, status) {
  if (status === "Expiring Soon") {
    if (!p.contract_end) return false;
    const yr = Number(String(p.contract_end).slice(0, 4));
    return Number.isFinite(yr) && yr > 0 && yr <= seasonEndYear();
  }
  if (status === "On Loan") return Boolean(p.on_loan);
  if (status === "Not On Loan") return !p.on_loan;
  if (status === "Free Agent") return p.league === "Free Agent" || !p.club_uid || p.club === "Free Agent";
  if (status === "Bargain Clause") return Boolean(p.bargain_clause);
  if (status === "Release Clause") return p.release_clause !== null && p.release_clause !== undefined && Number(p.release_clause) > 0;
  if (status === "Active Clause Trigger") return Boolean(p.clause_active_trigger);
  if (status === "HG Nation") return Boolean(p.hg_managed_nation);
  if (status === "HG Club") return Boolean(p.hg_managed_club);
  if (status === "Low Injury Risk") return p.injury_risk === "Low";
  if (status === "High Injury Risk") return p.injury_risk === "High";
  if (status === "Continental Exp") return p.cont_minutes !== null && p.cont_minutes !== undefined && Number(p.cont_minutes) > 0;
  return false;
}

function readBoundValue(selectEl, customEl, fallback) {
  if (!selectEl) return fallback;
  if (selectEl.value === "__custom__") {
    if (customEl && customEl.value !== "" && customEl.validity?.valid) {
      const val = Number.isFinite(customEl.valueAsNumber) ? customEl.valueAsNumber : Number(customEl.value);
      if (Number.isFinite(val) && val >= 0) return val;
    }
    const prev = Number(selectEl.dataset.lastNonCustom);
    return Number.isFinite(prev) ? prev : fallback;
  }
  selectEl.dataset.lastNonCustom = selectEl.value;
  const num = Number(selectEl.value);
  return Number.isFinite(num) ? num : fallback;
}

export function syncCustomBoundInputs() {
  const pairs = [
    [els.maxAge, els.maxAgeCustom],
    [els.maxVal, els.maxValCustom],
    [els.maxWage, els.maxWageCustom],
  ];
  for (const [sel, inp] of pairs) {
    if (!sel || !inp) continue;
    inp.hidden = sel.value !== "__custom__";
  }
}

export function readScalarFilters() {
  return {
    minimums: MIN_FILTERS.flatMap((filter) => {
      const input = els[filter.id];
      if (!input || input.value === "") return [];
      const value = input.tagName === "SELECT"
        ? Number(input.value)
        : input.validity.valid ? input.valueAsNumber : NaN;
      return Number.isFinite(value) ? [{ ...filter, value }] : [];
    }),
    minMins: Number(els.minMins.value),
    minRep: Number(els.minRep.value),
    hasRep: datasetHasClubReputation(activeDataset()),
    maxAge: readBoundValue(els.maxAge, els.maxAgeCustom, 99),
    maxVal: readBoundValue(els.maxVal, els.maxValCustom, 999999999),
    maxWage: readBoundValue(els.maxWage, els.maxWageCustom, 999999999),
    contractFilter: els.contract.value || "all",
    maxClause: els.maxClause?.value ? Number(els.maxClause.value) : null,
    maxInjuries: els.maxInjuries?.value !== "" && els.maxInjuries?.value !== undefined ? Number(els.maxInjuries.value) : null,
    search: normalizeSearchText(els.search.value),
    dynamicPct: els.dynamicPct.checked,
    agePeerPct: Boolean(els.agePeerPct?.checked),
    shrinkRates: Boolean(els.shrinkRates?.checked),
    includeHull: els.includeHull.checked,
  };
}

export function matchesSearch(player, query) {
  if (!query) return true;
  return normalizeSearchText(
    `${player.name ?? ""} ${player.club ?? ""} ${player.positions ?? ""} ${player.league ?? ""} ${player.nation ?? ""} ${player.second_nations ?? ""} ${player.hg_nations ?? ""} ${player.traits ?? ""}`
  ).includes(query);
}

export function matchesLocation(player, omitFacet = null) {
  const { leagues, clubs } = state.filters;
  return (omitFacet === "leagues" || !leagues.size || leagues.has(player.league || "Free Agent")) &&
    (omitFacet === "clubs" || !clubs.size || clubs.has(clubKeyOf(player)));
}

export function matchesPlayer(p, scalar, omitFacet = null) {
  if (!scalar.includeHull && p.is_hull) return false;
  if (!p.is_hull && p.minutes < scalar.minMins) return false;
  if (p.is_hull && p.minutes < 300) return false;
  if (scalar.hasRep && !p.is_hull && p.club_rep < scalar.minRep) return false;
  if (!p.is_hull && scalar.minimums.some(({ field, value }) => !Number.isFinite(p[field]) || p[field] < value)) {
    return false;
  }
  if (!p.is_hull && scalar.maxAge < 99 && (p.age === null || p.age === undefined || p.age > scalar.maxAge)) {
    return false;
  }
  if (!p.is_hull && scalar.maxVal < 999999999 && p.value !== null && p.value !== undefined && p.value > scalar.maxVal) {
    return false;
  }
  if (
    !p.is_hull &&
    scalar.maxWage < 999999999 &&
    p.wage !== null &&
    p.wage !== undefined &&
    p.wage > scalar.maxWage
  ) {
    return false;
  }
  if (!p.is_hull && scalar.contractFilter !== "all") {
    const yr = Number(String(p.contract_end || "").slice(0, 4));
    if (scalar.contractFilter.startsWith("lte:")) {
      const limit = Number(scalar.contractFilter.slice(4));
      if (!yr || yr > limit) return false;
    } else {
      const exact = Number(scalar.contractFilter);
      if (!yr || yr !== exact) return false;
    }
  }
  if (!p.is_hull && scalar.maxClause !== null && Number.isFinite(scalar.maxClause)) {
    const cl = p.release_clause;
    if (cl === null || cl === undefined || !Number.isFinite(Number(cl)) || Number(cl) <= 0 || Number(cl) > scalar.maxClause) {
      return false;
    }
  }
  if (!p.is_hull && scalar.maxInjuries !== null && Number.isFinite(scalar.maxInjuries)) {
    const inj = p.injuries_12m;
    if (inj === null || inj === undefined || !Number.isFinite(Number(inj)) || Number(inj) > scalar.maxInjuries) {
      return false;
    }
  }
  if (!matchesSearch(p, scalar.search) || !matchesLocation(p, omitFacet)) return false;

  if (omitFacet !== "positions" && state.filters.positions.size > 0) {
    const tokens = parsePlayerPositions(p.positions);
    if (!tokens.some((t) => state.filters.positions.has(t))) return false;
  }
  if (omitFacet !== "nations" && state.filters.nations.size > 0) {
    if (!state.filters.nations.has(p.nation || "")) return false;
  }
  if (omitFacet !== "feet" && state.filters.feet.size > 0) {
    if (!state.filters.feet.has(p.foot || "")) return false;
  }
  if (omitFacet !== "statuses" && state.filters.statuses.size > 0) {
    let anyStatus = false;
    for (const st of state.filters.statuses) {
      if (playerHasStatus(p, st)) {
        anyStatus = true;
        break;
      }
    }
    if (!anyStatus) return false;
  }
  if (omitFacet !== "traits" && state.filters.traits.size > 0) {
    const pTraits = String(p.traits ?? "")
      .split(";")
      .map((t) => t.trim())
      .filter(Boolean);
    if (!pTraits.some((t) => state.filters.traits.has(t))) return false;
  }
  return true;
}

export function getClubCatalog(dataset) {
  const cached = state.clubCatalogs.get(dataset);
  if (cached) return cached;
  const catalog = state.meta?.season === dataset.season ? state.meta?.club_catalog || [] : [];
  const map = new Map();
  for (const p of [...dataset.players, ...catalog]) {
    const key = clubKeyOf(p);
    if (!map.has(key)) {
      map.set(key, {
        key,
        club: clubNameOf(p),
        club_img_id: p.club_img_id || p.club_uid || "",
        league: p.league || "Free Agent",
      });
    }
  }
  state.clubCatalogs.set(dataset, map);
  return map;
}

export function pruneClubsBySelectedLeagues(dataset) {
  if (state.filters.clubs.size === 0 || state.filters.leagues.size === 0) return 0;
  const clubMap = getClubCatalog(dataset);
  let pruned = 0;
  for (const cKey of [...state.filters.clubs]) {
    const info = clubMap.get(cKey);
    if (!info || !state.filters.leagues.has(info.league)) {
      state.filters.clubs.delete(cKey);
      pruned += 1;
    }
  }
  return pruned;
}

export function updateTriggerButton(facetName, dataset) {
  const cfg = FACETS[facetName];
  const selected = state.filters[facetName];
  const labelEl = cfg.trigger.querySelector(".trigger-label");
  const badgeEl = cfg.trigger.querySelector(".trigger-badge");

  if (selected.size === 0) {
    labelEl.textContent = cfg.defaultText;
    badgeEl.hidden = true;
  } else if (selected.size === 1) {
    const only = [...selected][0];
    let text = only || "Unknown";
    if (facetName === "clubs" && dataset) {
      text = getClubCatalog(dataset).get(only)?.club || only;
    }
    labelEl.textContent = text;
    badgeEl.textContent = "1";
    badgeEl.hidden = false;
  } else {
    labelEl.textContent = `${selected.size} selected`;
    badgeEl.textContent = String(selected.size);
    badgeEl.hidden = false;
  }
}

export function renderFacetOptions(facetName, dataset) {
  const cfg = FACETS[facetName];
  updateTriggerButton(facetName, dataset);
  if (facetName === "clubs" && els.clubsScopeHint) {
    els.clubsScopeHint.textContent =
      state.filters.leagues.size > 0
        ? `${state.filters.leagues.size} league${state.filters.leagues.size > 1 ? "s" : ""} selected`
        : "All leagues";
  }
  if (!cfg.popover.matches(":popover-open")) return;

  const selected = state.filters[facetName];
  const scalar = readScalarFilters();
  const searchInput = cfg.popover.querySelector(".popover-search");
  const query = normalizeSearchText(searchInput?.value);

  const pool = dataset.players.filter((p) => matchesPlayer(p, scalar, facetName));
  const counts = new Map();
  const metaMap = new Map();

  if (facetName === "leagues") {
    for (const club of getClubCatalog(dataset).values()) counts.set(club.league, 0);
    for (const p of pool) {
      const val = p.league || "Free Agent";
      counts.set(val, (counts.get(val) || 0) + 1);
    }
    for (const val of selected) {
      if (!counts.has(val)) counts.set(val, 0);
    }
  } else if (facetName === "clubs") {
    const clubCatalog = getClubCatalog(dataset);
    for (const [key, info] of clubCatalog.entries()) {
      if (state.filters.leagues.size > 0 && !state.filters.leagues.has(info.league)) continue;
      counts.set(key, 0);
      metaMap.set(key, info);
    }
    for (const p of pool) {
      const key = clubKeyOf(p);
      if (counts.has(key)) counts.set(key, counts.get(key) + 1);
    }
  } else if (facetName === "positions") {
    for (const tok of POSITION_TOKENS) counts.set(tok, 0);
    for (const p of pool) {
      const seen = new Set(parsePlayerPositions(p.positions));
      for (const tok of seen) {
        counts.set(tok, (counts.get(tok) || 0) + 1);
      }
    }
  } else if (facetName === "nations") {
    for (const p of pool) {
      const val = p.nation || "";
      counts.set(val, (counts.get(val) || 0) + 1);
    }
    for (const val of selected) {
      if (!counts.has(val)) counts.set(val, 0);
    }
  } else if (facetName === "feet") {
    for (const f of FOOT_OPTIONS) counts.set(f, 0);
    for (const p of pool) {
      if (p.foot) counts.set(p.foot, (counts.get(p.foot) || 0) + 1);
    }
  } else if (facetName === "statuses") {
    for (const s of STATUS_OPTIONS) counts.set(s, 0);
    for (const p of pool) {
      for (const s of STATUS_OPTIONS) {
        if (playerHasStatus(p, s)) counts.set(s, (counts.get(s) || 0) + 1);
      }
    }
  } else if (facetName === "traits") {
    for (const p of pool) {
      const pTraits = String(p.traits ?? "")
        .split(";")
        .map((t) => t.trim())
        .filter(Boolean);
      for (const t of pTraits) {
        counts.set(t, (counts.get(t) || 0) + 1);
      }
    }
    for (const val of selected) {
      if (!counts.has(val)) counts.set(val, 0);
    }
  }

  let entries = [...counts.entries()].map(([value, count]) => {
    const info = metaMap.get(value);
    const label =
      facetName === "clubs"
        ? info?.club || value
        : facetName === "nations"
          ? value || "Unknown"
          : value;
    const sub = facetName === "clubs" ? info?.league || "" : "";
    const imgId = facetName === "clubs" ? info?.club_img_id || "" : "";
    return { value, label, sub, imgId, count, isSelected: selected.has(value) };
  });

  if (query) {
    entries = entries.filter(
      (e) => normalizeSearchText(e.label).includes(query) || normalizeSearchText(e.sub).includes(query)
    );
  }

  if (facetName === "positions") {
    const order = new Map(POSITION_TOKENS.map((t, i) => [t, i]));
    entries.sort((a, b) => (order.get(a.value) ?? 99) - (order.get(b.value) ?? 99));
  } else if (facetName !== "feet" && facetName !== "statuses") {
    let snapOrder = state.popoverOrderSnapshots.get(facetName);
    if (!snapOrder) {
      entries.sort((a, b) => {
        if (a.isSelected !== b.isSelected) return a.isSelected ? -1 : 1;
        if (b.count !== a.count) return b.count - a.count;
        return collator.compare(a.label, b.label);
      });
      snapOrder = new Map(entries.map((e, idx) => [e.value, idx]));
      state.popoverOrderSnapshots.set(facetName, snapOrder);
    } else {
      entries.sort((a, b) => {
        const ia = snapOrder.get(a.value);
        const ib = snapOrder.get(b.value);
        if (ia !== undefined && ib !== undefined) return ia - ib;
        if (ia !== undefined) return -1;
        if (ib !== undefined) return 1;
        if (b.count !== a.count) return b.count - a.count;
        return collator.compare(a.label, b.label);
      });
    }
  }

  const renderLimit = facetName === "clubs" ? state.clubOptionLimit : entries.length;
  if (facetName === "clubs") {
    els.clubListFooter.hidden = entries.length <= renderLimit;
    els.clubListCount.textContent = `${Math.min(renderLimit, entries.length).toLocaleString()} of ${entries.length.toLocaleString()} clubs`;
  }
  if (!entries.length) {
    cfg.listbox.innerHTML = `<div class="popover-empty">No matching options</div>`;
  } else {
    cfg.listbox.innerHTML = entries
      .slice(0, renderLimit)
      .map((e, idx) => {
        const logo =
          facetName === "clubs"
            ? `<img class="opt-logo" src="${clubImgUrl(e.imgId, e.label)}" alt="" width="20" height="20" loading="lazy" decoding="async">`
            : "";
        const subHtml = e.sub ? `<span class="opt-sub">${escapeHtml(e.sub)}</span>` : "";
        return `
          <button type="button" class="popover-option" role="option" tabindex="${idx === 0 ? "0" : "-1"}" data-value="${escapeHtml(e.value)}" aria-selected="${e.isSelected}">
            <span class="opt-main">
              <span class="opt-check" aria-hidden="true">${e.isSelected ? "✓" : ""}</span>
              ${logo}
              <span class="opt-text">
                <span class="opt-label">${escapeHtml(e.label)}</span>
                ${subHtml}
              </span>
            </span>
            <span class="opt-count">${e.count.toLocaleString()}</span>
          </button>
        `;
      })
      .join("");
  }
}

export function renderAllPopovers(dataset) {
  for (const facetName of Object.keys(FACETS)) {
    renderFacetOptions(facetName, dataset);
  }
}

export function getFilterRangeConflicts() {
  const conflicts = [];
  const minAge = els.minAge?.value !== "" && els.minAge?.validity?.valid ? els.minAge.valueAsNumber : NaN;
  const maxAge = readBoundValue(els.maxAge, els.maxAgeCustom, 99);
  if (Number.isFinite(minAge) && maxAge < 99 && minAge > maxAge) {
    conflicts.push(`Min Age (${minAge}) > Max Age (${maxAge})`);
  }
  const minVal = els.minVal?.value !== "" && els.minVal?.validity?.valid ? els.minVal.valueAsNumber : NaN;
  const maxVal = readBoundValue(els.maxVal, els.maxValCustom, 999999999);
  if (Number.isFinite(minVal) && maxVal < 999999999 && minVal > maxVal) {
    conflicts.push(`Min Value (${formatMoney(minVal)}) > Max Value (${formatMoney(maxVal)})`);
  }
  const minWage = els.minWage?.value !== "" && els.minWage?.validity?.valid ? els.minWage.valueAsNumber : NaN;
  const maxWage = readBoundValue(els.maxWage, els.maxWageCustom, 999999999);
  if (Number.isFinite(minWage) && maxWage < 999999999 && minWage > maxWage) {
    conflicts.push(`Min Wage (${formatMoney(minWage)}/wk) > Max Wage (${formatMoney(maxWage)}/wk)`);
  }
  return conflicts;
}

function formatValidationIssue(el, label, rangeMsg) {
  const v = el.validity;
  if (v?.badInput) return `${label} must be a valid number`;
  if (v?.stepMismatch) {
    return el.step === "1" ? `${label} must be a whole number` : `${label} must be a multiple of ${el.step}`;
  }
  return rangeMsg;
}

function getFilterValidationIssues() {
  const issues = [];
  const checks = [
    [els.minAge, "Min Age", "Min Age must be 0–60"],
    [els.minVal, "Min Transfer Value", "Min Transfer Value must be 0 or higher"],
    [els.minWage, "Min Weekly Wage", "Min Weekly Wage must be 0 or higher"],
    [els.maxAge?.value === "__custom__" ? els.maxAgeCustom : null, "Custom Max Age", "Custom Max Age must be 14–60", els.maxAgeCustom],
    [els.maxVal?.value === "__custom__" ? els.maxValCustom : null, "Custom Max Value", "Custom Max Value must be 0 or higher", els.maxValCustom],
    [els.maxWage?.value === "__custom__" ? els.maxWageCustom : null, "Custom Max Wage", "Custom Max Wage must be 0 or higher", els.maxWageCustom],
  ];
  for (const [activeEl, label, rangeMsg, resetEl] of checks) {
    const target = resetEl || activeEl;
    if (!activeEl) {
      target?.removeAttribute("aria-invalid");
      continue;
    }
    const invalid = (activeEl.value !== "" || Boolean(activeEl.validity?.badInput)) && !activeEl.validity?.valid;
    if (invalid) {
      activeEl.setAttribute("aria-invalid", "true");
      issues.push(formatValidationIssue(activeEl, label, rangeMsg));
    } else {
      activeEl.removeAttribute("aria-invalid");
    }
  }
  return issues;
}

export function describeActiveDefaultCaps(dataset = activeDataset()) {
  const caps = [];
  const hasRep = datasetHasClubReputation(dataset);
  const maxAge = readBoundValue(els.maxAge, els.maxAgeCustom, 99);
  const maxVal = readBoundValue(els.maxVal, els.maxValCustom, 999999999);
  const maxWage = readBoundValue(els.maxWage, els.maxWageCustom, 999999999);
  if (els.minMins.value !== "0") caps.push(`Mins ≥ ${els.minMins.value}`);
  if (maxAge < 99) caps.push(`Age ≤ ${maxAge}`);
  if (maxVal < 999999999) caps.push(`Value ≤ ${formatMoney(maxVal)}`);
  if (maxWage < 999999999) caps.push(`Wage ≤ ${formatMoney(maxWage)}/wk`);
  if (hasRep && els.minRep.value !== "0") caps.push(`Rep ≥ ${Number(els.minRep.value).toLocaleString()}`);
  return caps;
}

export function updateFilterMetaAndWarnings(chipCount = 0, dataset = activeDataset()) {
  const hasRep = datasetHasClubReputation(dataset);
  if (els.minRep) {
    els.minRep.disabled = !hasRep;
  }
  if (els.minRepNote) {
    els.minRepNote.hidden = hasRep;
  }
  const conflicts = getFilterRangeConflicts();
  const validationIssues = getFilterValidationIssues();
  if (els.filterWarning) {
    const messages = [
      ...(conflicts.length ? [`Filter conflict: ${conflicts.join(" · ")}. Adjust min/max bounds to see players.`] : []),
      ...validationIssues,
    ];
    if (messages.length) {
      els.filterWarning.textContent = messages.join(" · ");
      els.filterWarning.hidden = false;
    } else {
      els.filterWarning.textContent = "";
      els.filterWarning.hidden = true;
    }
  }
  if (els.filterToggleMeta) {
    const caps = describeActiveDefaultCaps(dataset);
    if (chipCount > 0) {
      const customText = `${chipCount} custom filter${chipCount > 1 ? "s" : ""} active`;
      els.filterToggleMeta.textContent = caps.length ? `${customText} · Active caps: ${caps.join(" · ")}` : customText;
    } else {
      els.filterToggleMeta.textContent = caps.length ? `Defaults: ${caps.join(" · ")}` : "All players";
    }
  }
  if (els.btnClearDefaults) {
    const maxAge = readBoundValue(els.maxAge, els.maxAgeCustom, 99);
    const maxVal = readBoundValue(els.maxVal, els.maxValCustom, 999999999);
    const minRep = Number(els.minRep?.value);
    const hasRestrictedDefaults =
      maxAge < 99 ||
      maxVal < 999999999 ||
      (hasRep && Number.isFinite(minRep) && minRep > 0);
    els.btnClearDefaults.hidden = !hasRestrictedDefaults;
  }
}

export function clearDefaultCaps(onRefresh) {
  const hadFocus = document.activeElement === els.btnClearDefaults;
  els.maxAge.value = "99";
  els.maxVal.value = "999999999";
  els.minRep.value = "0";
  if (els.maxAgeCustom) els.maxAgeCustom.value = "";
  if (els.maxValCustom) els.maxValCustom.value = "";
  syncCustomBoundInputs();
  onRefresh();
  if (hadFocus && els.btnClearDefaults?.hidden) {
    const fallbackFocus =
      !els.activeFiltersBar?.hidden && els.btnResetFilters ? els.btnResetFilters : els.btnToggleFilters;
    fallbackFocus?.focus?.();
  }
  showToast("Default age, value, and reputation caps cleared");
}

export function captureViewSnapshot() {
  const facets = {};
  for (const key of Object.keys(state.filters)) {
    facets[key] = [...state.filters[key]];
  }
  const scalars = {};
  for (const key of Object.keys(DEFAULT_FILTERS)) {
    const el = els[key];
    if (!el) continue;
    scalars[key] = typeof DEFAULT_FILTERS[key] === "boolean" ? el.checked : el.value;
  }
  scalars.maxAgeCustom = els.maxAgeCustom?.value || "";
  scalars.maxValCustom = els.maxValCustom?.value || "";
  scalars.maxWageCustom = els.maxWageCustom?.value || "";
  const roleVal = els.role.value || "overall";
  const customScore =
    roleVal === "__custom_draft__" && state.scoreConfig
      ? {
          method: state.scoreConfig.method || "percentile",
          metrics: state.scoreConfig.metrics
            .filter((m) => m.enabled)
            .map((m) => ({ key: m.key, weight: m.weight, higher_is_better: m.higher_is_better })),
        }
      : null;
  const sorters = state.tabulatorTable
    ? state.tabulatorTable
        .getSorters()
        .filter((s) => s.field)
        .map((s) => ({ column: s.field, dir: s.dir }))
    : [];
  return {
    pos: state.pos,
    search: els.search.value,
    facets,
    scalars,
    role: roleVal,
    scoreMethod: state.scoreConfig?.method || "percentile",
    customScore,
    sort: sorters,
    benchmark: els.benchmark?.value ?? "",
    scatterX: els.scatterX.value,
    scatterY: els.scatterY.value,
  };
}

export function isNonDefaultView(snap) {
  if (!snap) return false;
  const pos = snap.pos || "ST";
  if (pos !== "ST") return true;
  if (snap.search) return true;
  if (Object.values(snap.facets || {}).some((arr) => Array.isArray(arr) && arr.length > 0)) return true;
  for (const [k, defVal] of Object.entries(DEFAULT_FILTERS)) {
    if (snap.scalars?.[k] !== undefined && snap.scalars[k] !== defVal) return true;
  }
  if (snap.role && snap.role !== "overall") return true;
  if (snap.scoreMethod && snap.scoreMethod !== "percentile") return true;
  if (snap.customScore?.metrics?.length) return true;
  const [defX, defY] = DEFAULT_AXES[pos] || [];
  if ((snap.scatterX && defX && snap.scatterX !== defX) || (snap.scatterY && defY && snap.scatterY !== defY)) {
    return true;
  }
  if (Array.isArray(snap.sort) && snap.sort.length > 0) {
    if (snap.sort.length > 1 || snap.sort[0].column !== "active_score" || snap.sort[0].dir !== "desc") {
      return true;
    }
  }
  return false;
}

let isApplyingViewSnapshot = false;

export function persistLastViewSnapshot() {
  if (isApplyingViewSnapshot) return;
  const snap = captureViewSnapshot();
  if (isNonDefaultView(snap)) {
    saveLastView(snap);
  } else {
    state.lastView = null;
    try {
      localStorage.removeItem(LAST_VIEW_KEY);
    } catch {
      // Ignore storage errors
    }
  }
}

export function renderSavedViewsSelect(selectedId = "") {
  if (!els.savedViewSelect) return;
  const views = Array.isArray(state.savedViews) ? state.savedViews : [];
  els.savedViewSelect.innerHTML = [
    `<option value="">— Saved Views —</option>`,
    ...views.map((v) => `<option value="${escapeHtml(v.id)}">${escapeHtml(v.name)} (${escapeHtml(v.pos || "ST")})</option>`),
  ].join("");
  els.savedViewSelect.value = selectedId && views.some((v) => v.id === selectedId) ? selectedId : "";
  const hasSel = Boolean(els.savedViewSelect.value);
  if (els.btnDeleteView) els.btnDeleteView.disabled = !hasSel;
  if (els.btnUpdateView) els.btnUpdateView.disabled = !hasSel;
  if (els.btnRenameView) els.btnRenameView.disabled = !hasSel;
  const activeView = views.find((v) => v.id === els.savedViewSelect.value);
  if (els.viewNameInput && activeView && document.activeElement !== els.viewNameInput) {
    els.viewNameInput.value = activeView.name;
  }
}

export async function applyViewSnapshot(snap, selectPositionFn, refreshFn) {
  if (!snap) return;
  isApplyingViewSnapshot = true;
  try {
    els.search.value = snap.search || "";
    for (const key of Object.keys(state.filters)) {
      state.filters[key].clear();
      for (const val of snap.facets?.[key] || []) {
        state.filters[key].add(val);
      }
    }
    const droppedFilters = [];
    for (const [id, defVal] of Object.entries(DEFAULT_FILTERS)) {
      const el = els[id];
      if (!el) continue;
      const val = snap.scalars?.[id] ?? defVal;
      if (typeof defVal === "boolean") {
        el.checked = Boolean(val);
      } else if (el.tagName === "SELECT") {
        const strVal = String(val);
        if ([...el.options].some((o) => o.value === strVal)) {
          el.value = strVal;
        } else {
          el.value = String(defVal);
          droppedFilters.push(id === "contract" ? "Contract" : id);
        }
      } else {
        el.value = String(val);
      }
    }
    if (droppedFilters.length) {
      showToast(`Saved view used an unavailable ${droppedFilters.join(", ")} option — reset to default`);
    }
    if (els.maxAgeCustom) els.maxAgeCustom.value = String(snap.scalars?.maxAgeCustom ?? "");
    if (els.maxValCustom) els.maxValCustom.value = String(snap.scalars?.maxValCustom ?? "");
    if (els.maxWageCustom) els.maxWageCustom.value = String(snap.scalars?.maxWageCustom ?? "");
    syncCustomBoundInputs();
    const targetPos = snap.pos || state.pos;
    if (targetPos !== state.pos && selectPositionFn) {
      await selectPositionFn(targetPos);
    }
    const dataset = activeDataset();
    if (dataset && snap.role === "__custom_draft__" && snap.customScore?.metrics?.length) {
      const catalog = getMetricCatalog(dataset);
      const savedMap = new Map(snap.customScore.metrics.map((m) => [m.key, m]));
      state.scoreConfig = {
        pos: dataset.position,
        roleSlug: "__custom_draft__",
        presetId: null,
        method: snap.customScore.method || snap.scoreMethod || "percentile",
        metrics: catalog.list.map((cat) => {
          const saved = savedMap.get(cat.key);
          return {
            key: cat.key,
            weight: saved ? Math.max(0, Math.min(5, Number(saved.weight) || 0)) : 1,
            higher_is_better: saved ? Boolean(saved.higher_is_better) : cat.higher_is_better,
            enabled: Boolean(saved),
          };
        }),
      };
      state.customDrafts[dataset.position] = state.scoreConfig;
      refreshRoleSelectOptions(dataset, "__custom_draft__");
    } else if (snap.role && [...els.role.options].some((o) => o.value === snap.role)) {
      if (dataset) {
        delete state.customDrafts[dataset.position];
        state.scoreConfig = buildScoreConfigFromRole(
          dataset,
          snap.role,
          snap.role.startsWith("custom:") ? null : snap.scoreMethod || "percentile"
        );
        refreshRoleSelectOptions(dataset, state.scoreConfig.roleSlug);
      } else {
        els.role.value = snap.role;
      }
    } else if (snap.role && snap.role.startsWith("custom:") && dataset) {
      delete state.customDrafts[dataset.position];
      state.scoreConfig = buildScoreConfigFromRole(dataset, "overall", snap.scoreMethod || "percentile");
      refreshRoleSelectOptions(dataset, "overall");
      showToast("Saved view's custom preset was deleted — using Overall");
    }
    if (snap.benchmark !== undefined && els.benchmark && [...els.benchmark.options].some((o) => o.value === snap.benchmark)) {
      els.benchmark.value = snap.benchmark;
    }
    if (snap.scatterX && [...els.scatterX.options].some((o) => o.value === snap.scatterX)) {
      els.scatterX.value = snap.scatterX;
    }
    if (snap.scatterY && [...els.scatterY.options].some((o) => o.value === snap.scatterY)) {
      els.scatterY.value = snap.scatterY;
    }
    syncScatterPresetSelect(state.pos);
    await refreshFn();
    if (Array.isArray(snap.sort) && snap.sort.length && state.tabulatorTable) {
      try {
        state.tabulatorTable.setSort(snap.sort);
      } catch {
        // Ignore unknown columns on sort restore
      }
    }
  } finally {
    isApplyingViewSnapshot = false;
  }
  persistLastViewSnapshot();
}

export function renderActiveFilterChips(dataset, onRefresh) {
  const chips = [];
  const scalar = readScalarFilters();

  if (scalar.search) {
    chips.push({ type: "search", label: `Search: "${els.search.value.trim()}"` });
  }
  for (const val of state.filters.leagues) {
    chips.push({ type: "facet", facet: "leagues", value: val, label: `League: ${val}` });
  }
  const clubMap = dataset ? getClubCatalog(dataset) : new Map();
  for (const val of state.filters.clubs) {
    const info = clubMap.get(val);
    const name = info ? `${info.club} (${info.league})` : val;
    chips.push({ type: "facet", facet: "clubs", value: val, label: `Club: ${name}` });
  }
  for (const val of state.filters.positions) {
    chips.push({ type: "facet", facet: "positions", value: val, label: `Pos: ${val}` });
  }
  for (const val of state.filters.nations) {
    chips.push({ type: "facet", facet: "nations", value: val, label: `Nation: ${val || "Unknown"}` });
  }
  for (const val of state.filters.feet) {
    chips.push({ type: "facet", facet: "feet", value: val, label: `Foot: ${val}` });
  }
  for (const val of state.filters.statuses) {
    chips.push({ type: "facet", facet: "statuses", value: val, label: `Status: ${val}` });
  }
  for (const val of state.filters.traits) {
    chips.push({ type: "facet", facet: "traits", value: val, label: `Trait: ${val}` });
  }

  if (els.minMins.value && els.minMins.value !== DEFAULT_FILTERS.minMins) {
    chips.push({ type: "scalar", id: "minMins", label: `Min Mins: ${els.minMins.value}+` });
  }
  for (const { id, label, prefix, suffix, value } of scalar.minimums) {
    chips.push({ type: "scalar", id, label: `${label}: ≥ ${prefix}${value.toLocaleString()}${suffix}` });
  }
  const boundSpecs = [
    {
      id: "maxAge",
      selectEl: els.maxAge,
      customEl: els.maxAgeCustom,
      offVal: 99,
      offLabel: "Age Cap: Off (≤25 default)",
      fmtLabel: (v) => `Max Age: ≤ ${v}`,
    },
    {
      id: "maxVal",
      selectEl: els.maxVal,
      customEl: els.maxValCustom,
      offVal: 999999999,
      offLabel: "Value Cap: Off (≤£15M default)",
      fmtLabel: (v) => `Max Value: ≤ ${formatMoney(v)}`,
    },
    {
      id: "maxWage",
      selectEl: els.maxWage,
      customEl: els.maxWageCustom,
      offVal: 999999999,
      offLabel: null,
      fmtLabel: (v) => `Max Wage: ≤ ${formatMoney(v)}/wk`,
    },
  ];
  for (const { id, selectEl, customEl, offVal, offLabel, fmtLabel } of boundSpecs) {
    if (!selectEl || selectEl.value === DEFAULT_FILTERS[id]) continue;
    const isCustom = selectEl.value === "__custom__";
    const isBlankOrInvalidCustom =
      isCustom && (!customEl || customEl.value === "" || !customEl.validity?.valid);
    const val = readBoundValue(selectEl, customEl, offVal);
    if (isCustom && val === Number(DEFAULT_FILTERS[id])) continue;
    const isOff = selectEl.value === String(offVal) || val >= offVal;
    const baseLabel = isOff ? offLabel : fmtLabel(val);
    if (!baseLabel) continue;
    chips.push({
      type: "scalar",
      id,
      relaxed: isOff,
      label: isBlankOrInvalidCustom ? `${baseLabel} (fallback)` : baseLabel,
    });
  }
  if (els.contract.value && els.contract.value !== DEFAULT_FILTERS.contract) {
    const txt = els.contract.selectedOptions[0]?.textContent || els.contract.value;
    chips.push({ type: "scalar", id: "contract", label: `Contract: ${txt}` });
  }
  if (els.maxClause?.value) {
    chips.push({ type: "scalar", id: "maxClause", label: `Clause: ≤ ${formatMoney(Number(els.maxClause.value))}` });
  }
  if (els.maxInjuries?.value !== "" && els.maxInjuries?.value !== undefined) {
    chips.push({ type: "scalar", id: "maxInjuries", label: `Injuries (12m): ≤ ${els.maxInjuries.value}` });
  }
  const hasRep = datasetHasClubReputation(dataset);
  if (hasRep && els.minRep.value && els.minRep.value !== DEFAULT_FILTERS.minRep) {
    chips.push({
      type: "scalar",
      id: "minRep",
      relaxed: els.minRep.value === "0",
      label: els.minRep.value === "0" ? "Rep Cap: Off (5,500+ default)" : `Min Rep: ${els.minRep.value}+`,
    });
  }
  if (els.dynamicPct.checked !== DEFAULT_FILTERS.dynamicPct) {
    chips.push({ type: "scalar", id: "dynamicPct", label: "Global percentiles" });
  }
  if (els.agePeerPct && els.agePeerPct.checked !== DEFAULT_FILTERS.agePeerPct) {
    chips.push({ type: "scalar", id: "agePeerPct", label: "Age-peer scoring" });
  }
  if (els.shrinkRates && els.shrinkRates.checked !== DEFAULT_FILTERS.shrinkRates) {
    chips.push({ type: "scalar", id: "shrinkRates", label: "Shrunk per-90 rates" });
  }
  if (els.includeHull.checked !== DEFAULT_FILTERS.includeHull) {
    chips.push({ type: "scalar", id: "includeHull", label: "Exclude managed club" });
  }

  updateFilterMetaAndWarnings(chips.length, dataset);

  if (!chips.length) {
    els.activeFiltersBar.hidden = true;
    els.activeFiltersChips.innerHTML = "";
    return;
  }

  els.activeFiltersBar.hidden = false;
  els.activeFiltersChips.innerHTML = chips
    .map((c, idx) => {
      const cls = c.relaxed ? "chip-btn is-relaxed" : "chip-btn";
      const actionVerb = c.relaxed ? "Restore default for" : "Remove";
      return `<button type="button" class="${cls}" data-chip-idx="${idx}" title="${escapeHtml(actionVerb)} ${escapeHtml(c.label)}" aria-label="${escapeHtml(actionVerb)} ${escapeHtml(
        c.label
      )} filter"><span>${escapeHtml(c.label)}</span><span class="chip-x" aria-hidden="true">×</span></button>`;
    })
    .join("");

  els.activeFiltersChips.querySelectorAll(".chip-btn").forEach((btn) => {
    const chipIdx = Number(btn.dataset.chipIdx);
    const chip = chips[chipIdx];
    if (!chip) return;
    btn.addEventListener("click", () => {
      const wasFocused = document.activeElement === btn;
      let prunedClubs = 0;
      if (chip.type === "search") {
        els.search.value = "";
      } else if (chip.type === "facet") {
        state.filters[chip.facet].delete(chip.value);
        if (chip.facet === "leagues") prunedClubs = pruneClubsBySelectedLeagues(dataset);
      } else if (chip.type === "scalar") {
        if (chip.id === "dynamicPct") els.dynamicPct.checked = DEFAULT_FILTERS.dynamicPct;
        else if (chip.id === "agePeerPct" && els.agePeerPct) els.agePeerPct.checked = DEFAULT_FILTERS.agePeerPct;
        else if (chip.id === "shrinkRates" && els.shrinkRates) els.shrinkRates.checked = DEFAULT_FILTERS.shrinkRates;
        else if (chip.id === "includeHull") els.includeHull.checked = DEFAULT_FILTERS.includeHull;
        else els[chip.id].value = DEFAULT_FILTERS[chip.id];
        if (chip.id === "maxAge" && els.maxAgeCustom) els.maxAgeCustom.value = "";
        if (chip.id === "maxVal" && els.maxValCustom) els.maxValCustom.value = "";
        if (chip.id === "maxWage" && els.maxWageCustom) els.maxWageCustom.value = "";
        syncCustomBoundInputs();
      }
      onRefresh();
      if (prunedClubs > 0) {
        showToast(`Removed ${prunedClubs} club filter${prunedClubs > 1 ? "s" : ""} outside selected leagues`);
      }
      if (wasFocused) {
        const remaining = [...els.activeFiltersChips.querySelectorAll(".chip-btn")];
        const nextFocus =
          remaining[Math.min(chipIdx, remaining.length - 1)] ||
          (!els.activeFiltersBar?.hidden && els.btnResetFilters ? els.btnResetFilters : els.btnToggleFilters);
        nextFocus?.focus?.();
      }
    });
  });
}

export function saveCurrentView(showToastFn = showToast) {
  const views = Array.isArray(state.savedViews) ? state.savedViews : [];
  const roleLabel = els.role?.selectedOptions?.[0]?.textContent?.trim() || "Overall";
  const snap = captureViewSnapshot();
  const scope = snap.facets.leagues?.length === 1 ? snap.facets.leagues[0] : state.pos;
  const customName = els.viewNameInput?.value.trim() || "";
  const name = customName || `${scope} · ${roleLabel} (#${views.length + 1})`;
  if (els.viewNameInput && customName) els.viewNameInput.value = "";
  const id = `v_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`;
  const entry = { id, name, ...snap };
  state.savedViews = [...views, entry];
  saveSavedViews();
  renderSavedViewsSelect(id);
  showToastFn(`Saved view "${name}"`);
}

export function updateSelectedView(showToastFn = showToast) {
  const id = els.savedViewSelect?.value;
  if (!id) return;
  const views = Array.isArray(state.savedViews) ? state.savedViews : [];
  const idx = views.findIndex((v) => v.id === id);
  if (idx < 0) return;
  const snap = captureViewSnapshot();
  const newName = els.viewNameInput?.value.trim() || views[idx].name;
  const updated = { ...views[idx], ...snap, id, name: newName };
  state.savedViews = views.map((v, i) => (i === idx ? updated : v));
  saveSavedViews();
  renderSavedViewsSelect(id);
  showToastFn(`Updated view "${newName}"`);
}

export function renameSelectedView(showToastFn = showToast) {
  const id = els.savedViewSelect?.value;
  const newName = els.viewNameInput?.value.trim() || "";
  if (!id || !newName) {
    showToastFn("Enter a view name to rename");
    return;
  }
  const views = Array.isArray(state.savedViews) ? state.savedViews : [];
  if (!views.some((v) => v.id === id)) return;
  state.savedViews = views.map((v) => (v.id === id ? { ...v, name: newName } : v));
  saveSavedViews();
  renderSavedViewsSelect(id);
  showToastFn(`Renamed view to "${newName}"`);
}

export function resetAllFilters(onRefresh) {
  const focusInBar =
    document.activeElement === els.btnResetFilters ||
    Boolean(document.activeElement?.closest?.(".table-empty-placeholder"));
  els.search.value = "";
  for (const key of Object.keys(state.filters)) {
    state.filters[key].clear();
  }
  for (const cfg of Object.values(FACETS)) {
    const input = cfg.popover.querySelector(".popover-search");
    if (input) input.value = "";
  }
  for (const [id, value] of Object.entries(DEFAULT_FILTERS)) {
    if (typeof value === "boolean") els[id].checked = value;
    else els[id].value = value;
  }
  if (els.maxAgeCustom) els.maxAgeCustom.value = "";
  if (els.maxValCustom) els.maxValCustom.value = "";
  if (els.maxWageCustom) els.maxWageCustom.value = "";
  syncCustomBoundInputs();
  onRefresh();
  if (focusInBar) {
    (!els.filterGrid?.hidden && els.search ? els.search : els.btnToggleFilters)?.focus?.();
  }
  showToast("All filters reset");
}

export function positionPopoverFallback(popover, trigger) {
  if (CSS.supports("position-area: block-end")) return;
  if (!trigger) return;
  const rect = trigger.getBoundingClientRect();
  const popRect = popover.getBoundingClientRect();
  const popW = popRect.width || 280;
  const popH = popRect.height || 300;

  let left = rect.left;
  if (popover.id === "column-chooser-popover" || popover.id === "pop-saved-views" || popover.id === "pop-shortcuts") {
    left = rect.right - popW;
  }
  left = Math.max(8, Math.min(window.innerWidth - popW - 8, left));

  let top = rect.bottom + 4;
  if (top + popH + 8 > window.innerHeight && rect.top > popH + 8) {
    top = rect.top - popH - 4;
  }
  top = Math.max(8, Math.min(window.innerHeight - popH - 8, top));

  popover.style.left = `${left}px`;
  popover.style.top = `${top}px`;
}

export function wirePopoverBehaviors({ onRefresh, onOpenColumnChooser }) {
  const allPopovers = [
    ...Object.values(FACETS).map((f) => ({ popover: f.popover, trigger: f.trigger, facet: f })),
    { popover: els.columnChooserPopover, trigger: els.btnColumnChooser, facet: null },
    ...(els.popSavedViews && els.btnViewsMenu
      ? [{ popover: els.popSavedViews, trigger: els.btnViewsMenu, facet: null }]
      : []),
    ...(els.popShortcuts && els.btnShortcutsHelp
      ? [{ popover: els.popShortcuts, trigger: els.btnShortcutsHelp, facet: null }]
      : []),
  ];

  for (const { popover, trigger, facet } of allPopovers) {
    popover.addEventListener("toggle", (ev) => {
      const isOpen = ev.newState === "open";
      trigger.setAttribute("aria-expanded", String(isOpen));
      if (!isOpen) {
        if (facet) state.popoverOrderSnapshots.delete(popover.dataset.facet);
        if (popover.contains(document.activeElement)) {
          trigger?.focus?.();
        }
        return;
      }
      if (isOpen) {
        if (popover === els.columnChooserPopover) {
          onOpenColumnChooser();
        } else if (facet) {
          const ds = activeDataset();
          if (ds) {
            const name = popover.dataset.facet;
            state.popoverOrderSnapshots.delete(name);
            const input = popover.querySelector(".popover-search");
            const clearSearchBtn = popover.querySelector(".popover-search-clear");
            if (input) input.value = "";
            if (clearSearchBtn) clearSearchBtn.hidden = true;
            if (name === "clubs") state.clubOptionLimit = CLUB_PAGE_SIZE;
            renderFacetOptions(name, ds);
          }
        }
        requestAnimationFrame(() => {
          positionPopoverFallback(popover, trigger);
          const focusTarget = popover.querySelector(
            '.popover-search, .view-name-input, [role="option"][tabindex="0"], [role="option"], button'
          );
          if (focusTarget) focusTarget.focus();
        });
      }
    });

    if (facet) {
      const searchEl = popover.querySelector(".popover-search");
      const clearSearchBtn = popover.querySelector(".popover-search-clear");
      if (searchEl) {
        searchEl.addEventListener("input", () => {
          if (clearSearchBtn) clearSearchBtn.hidden = !searchEl.value;
          const ds = activeDataset();
          const name = popover.dataset.facet;
          if (name === "clubs") state.clubOptionLimit = CLUB_PAGE_SIZE;
          if (ds) renderFacetOptions(name, ds);
        });
        searchEl.addEventListener("keydown", (ev) => {
          if (ev.key === "ArrowDown") {
            const firstOpt = facet.listbox.querySelector('[role="option"]');
            if (firstOpt) {
              ev.preventDefault();
              firstOpt.focus();
            }
          } else if (ev.key === "Enter") {
            const opts = facet.listbox.querySelectorAll('[role="option"]');
            if (opts.length === 1) {
              ev.preventDefault();
              opts[0].click();
            }
          }
        });
      }
      if (clearSearchBtn && searchEl) {
        clearSearchBtn.addEventListener("click", () => {
          searchEl.value = "";
          clearSearchBtn.hidden = true;
          const ds = activeDataset();
          if (ds) renderFacetOptions(popover.dataset.facet, ds);
          searchEl.focus();
        });
      }

      const clearBtn = popover.querySelector('[data-action="clear-facet"]');
      if (clearBtn) {
        clearBtn.addEventListener("click", () => {
          const name = popover.dataset.facet;
          state.filters[name].clear();
          if (searchEl) searchEl.value = "";
          if (clearSearchBtn) clearSearchBtn.hidden = true;
          onRefresh();
        });
      }

      facet.listbox.addEventListener("click", (ev) => {
        const opt = ev.target.closest('[role="option"]');
        if (!opt) return;
        const name = popover.dataset.facet;
        const val = opt.dataset.value ?? "";
        if (state.filters[name].has(val)) {
          state.filters[name].delete(val);
        } else {
          state.filters[name].add(val);
        }
        let prunedClubs = 0;
        if (name === "leagues") {
          const ds = activeDataset();
          if (ds) prunedClubs = pruneClubsBySelectedLeagues(ds);
        }
        onRefresh();
        if (prunedClubs > 0) {
          showToast(`Removed ${prunedClubs} club filter${prunedClubs > 1 ? "s" : ""} outside selected leagues`);
        }
        const refreshed = facet.listbox.querySelector(`[role="option"][data-value="${CSS.escape(val)}"]`);
        if (refreshed) {
          facet.listbox.querySelectorAll('[role="option"]').forEach((o) => {
            o.tabIndex = o === refreshed ? 0 : -1;
          });
          refreshed.focus();
        }
      });

      facet.listbox.addEventListener("focusin", (ev) => {
        const opt = ev.target.closest?.('[role="option"]');
        if (!opt) return;
        facet.listbox.querySelectorAll('[role="option"]').forEach((o) => {
          o.tabIndex = o === opt ? 0 : -1;
        });
      });

      facet.listbox.addEventListener("keydown", (ev) => {
        const opts = [...facet.listbox.querySelectorAll('[role="option"]')];
        if (!opts.length) return;
        const idx = opts.indexOf(document.activeElement);
        const focusOpt = (nextIdx) => {
          opts.forEach((o, i) => {
            o.tabIndex = i === nextIdx ? 0 : -1;
          });
          opts[nextIdx].focus();
        };
        if (ev.key === "ArrowDown") {
          ev.preventDefault();
          focusOpt(Math.min(opts.length - 1, idx + 1));
        } else if (ev.key === "ArrowUp") {
          ev.preventDefault();
          focusOpt(Math.max(0, idx <= 0 ? 0 : idx - 1));
        } else if (ev.key === "Home") {
          ev.preventDefault();
          focusOpt(0);
        } else if (ev.key === "End") {
          ev.preventDefault();
          focusOpt(opts.length - 1);
        } else if (ev.key === " " || ev.key === "Enter") {
          if (idx >= 0) {
            ev.preventDefault();
            opts[idx].click();
          }
        }
      });
    }
  }

  const repositionOpen = () => {
    if (CSS.supports("position-area: block-end")) return;
    for (const { popover, trigger } of allPopovers) {
      if (popover.matches(":popover-open")) {
        positionPopoverFallback(popover, trigger);
      }
    }
  };
  window.addEventListener("resize", repositionOpen);
  window.addEventListener("scroll", repositionOpen, { passive: true });
}
