import {
  CLUB_PAGE_SIZE,
  MIN_FILTERS,
  POS_LABELS,
  SCATTER_PRESETS,
  SQUAD_PAGE_SIZE,
  collator,
} from "./modules/constants.js";
import {
  FACETS,
  activeDataset,
  els,
  saveColPrefs,
  saveSavedViews,
  saveShortlist,
  saveUiPrefs,
  seasonEndYear,
  state,
} from "./modules/state.js";
import {
  clubImgUrl,
  clubNameOf,
  copyPlayerName,
  downloadCsv,
  enableLightDismissFallback,
  escapeHtml,
  getThemeColors,
  isDarkColorScheme,
  normalizeSearchText,
  parsePlayerPositions,
  playerName,
  resolveCsvHeaderLabel,
  showToast,
} from "./modules/utils.js";
import {
  buildScoreConfigFromRole,
  computePoolRows,
  datasetHasClubReputation,
  getActiveLeagueTarget,
  getDatasetLeagueTiers,
  refreshRoleSelectOptions,
} from "./modules/scoring.js";
import {
  applyViewSnapshot,
  clearDefaultCaps,
  describeActiveDefaultCaps,
  getClubCatalog,
  getFilterRangeConflicts,
  isNonDefaultView,
  matchesLocation,
  matchesPlayer,
  matchesSearch,
  persistLastViewSnapshot,
  readScalarFilters,
  renameSelectedView,
  renderActiveFilterChips,
  renderAllPopovers,
  renderFacetOptions,
  renderSavedViewsSelect,
  resetAllFilters,
  saveCurrentView,
  syncCustomBoundInputs,
  updateSelectedView,
  wirePopoverBehaviors,
} from "./modules/filters.js";
import {
  populateScatterAxes,
  renderPlayerProgression,
  renderScatter,
  resetScatterZoom,
  syncScatterPresetSelect,
} from "./modules/charts.js";
import {
  filteredShortlist,
  openPlayerDialog,
  openShortlistedPlayer,
  refreshShortlistDatasets,
  renderShortlist,
  stepPlayerDialog,
  toggleRowShortlist,
  updateShortlistCompareButton,
} from "./modules/profile.js";
import {
  getTableHeight,
  initOrUpdateTable,
  renderColumnChooser,
  updateColumnChooserBadge,
  updateCompareSelectedButton,
} from "./modules/table.js";
import { wireScoreDialogEvents } from "./modules/scoreDialog.js";

const appErrorBanner = document.getElementById("app-error-banner");
const firstRunCta = document.getElementById("first-run-cta");
const firstRunSaveNote = document.getElementById("first-run-save-note");
const btnFirstRunBuild = document.getElementById("btn-first-run-build");

let isBootstrapping = true;
let isApplyingStartupView = false;
let isApplyingUrlState = false;
let newestSaveStale = false;
let lastSuccessfulPoolSummary = "";
let isGraphicsWarming = false;
let hasServerSeasonsApi = false;
let lastPoolMeta = null;

function findTableRow(uid) {
  if (!state.tabulatorTable || !uid) return null;
  if (!state.filtered?.some((r) => r.uid === uid)) return null;
  return state.tabulatorTable.getRows().find((r) => r.getData()?.uid === uid) || null;
}

function reformatTableRow(uid) {
  findTableRow(uid)?.reformat?.();
}

function renderTableEmptyState(message, onRetry = null) {
  if (!els.scoutingTable) return;
  if (state.tabulatorTable) {
    state.tableUpdateSeq += 1;
    try {
      state.tabulatorTable.clearData?.();
      state.tabulatorTable.destroy?.();
    } catch {
      // Ignore Tabulator teardown errors
    }
    state.tabulatorTable = null;
    state.tabulatorBuilt = false;
    state.tabulatorBuiltPromise = null;
    state.lastTablePos = null;
    state.lastTableColSig = "";
  }
  const sortPill = document.getElementById("table-sort-pill");
  if (sortPill) {
    sortPill.hidden = true;
    sortPill.textContent = "";
  }
  const wrap = document.createElement("div");
  wrap.className = "table-empty-state";
  wrap.setAttribute("role", "status");
  const msg = document.createElement("span");
  msg.textContent = message;
  wrap.append(msg);
  if (typeof onRetry === "function") {
    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "btn secondary btn-compact";
    retryBtn.textContent = "Retry";
    retryBtn.addEventListener("click", () => {
      clearAppError();
      onRetry();
    });
    wrap.append(retryBtn);
  }
  els.scoutingTable.replaceChildren(wrap);
}

function setFiltersCollapsed(collapsed, persist = true) {
  if (!els.filterGrid || !els.btnToggleFilters) return;
  els.filterGrid.hidden = collapsed;
  els.btnToggleFilters.setAttribute("aria-expanded", String(!collapsed));
  els.btnToggleFilters.closest(".filters-header")?.classList.toggle("is-collapsed", collapsed);
  if (persist) {
    state.uiPrefs.filtersCollapsed = collapsed;
    saveUiPrefs();
  }
}

function setScatterCollapsed(collapsed, persist = true) {
  if (!els.scatterBody || !els.btnToggleScatter) return;
  els.scatterBody.hidden = collapsed;
  els.btnToggleScatter.setAttribute("aria-expanded", String(!collapsed));
  els.btnToggleScatter.closest(".scatter-header")?.classList.toggle("is-collapsed", collapsed);
  syncExportButtonStates();
  if (!collapsed) requestAnimationFrame(() => state.scatterChart?.resize());
  if (persist) {
    state.uiPrefs.scatterCollapsed = collapsed;
    saveUiPrefs();
  }
}

function syncPanelCollapseStates() {
  if (typeof state.uiPrefs?.filtersCollapsed === "boolean") {
    setFiltersCollapsed(state.uiPrefs.filtersCollapsed, false);
  }
  if (typeof state.uiPrefs?.scatterCollapsed === "boolean") {
    setScatterCollapsed(state.uiPrefs.scatterCollapsed, false);
  }
}

function syncUrlFromState(replace = false) {
  if (isApplyingUrlState) return;
  try {
    const url = new URL(window.location.href);
    const latestSeason = state.seasons?.[0]?.season || state.meta?.season || null;
    const roleVal = els.role?.value || "overall";
    if (state.season && state.season !== latestSeason) url.searchParams.set("season", state.season);
    else url.searchParams.delete("season");
    if (state.pos && state.pos !== "ST") url.searchParams.set("pos", state.pos);
    else url.searchParams.delete("pos");
    if (roleVal && roleVal !== "overall" && roleVal !== "__custom_draft__") url.searchParams.set("role", roleVal);
    else url.searchParams.delete("role");
    const nextUrl = `${url.pathname}${url.search}${url.hash}`;
    const curUrl = `${window.location.pathname}${window.location.search}${window.location.hash}`;
    if (nextUrl === curUrl) return;
    if (replace) window.history.replaceState(null, "", nextUrl);
    else window.history.pushState(null, "", nextUrl);
  } catch {
    // Ignore history API restrictions
  }
}

function formatSaveMetaText() {
  if (!state.meta) return;
  const seasonLabel = state.meta.season ? `Season ${state.meta.season} · ` : "";
  const gfxNote = isGraphicsWarming ? " · Indexing graphics…" : "";
  els.saveMeta.textContent = `FM27 · ${seasonLabel}${state.meta.in_game_date || ""} · ${state.meta.save_file || ""} · Stats-Only${gfxNote}`;
}

function syncGraphicsStatus(status) {
  const gfx = status?.graphics;
  if (!gfx) return;
  isGraphicsWarming = Boolean(gfx.is_warming);
  if (state.meta) formatSaveMetaText();
  if (els.clubCrest) {
    els.clubCrest.title =
      gfx.ready && !gfx.is_warming && gfx.entry_count === 0
        ? "No local FM27 graphics pack indexed — using fallback crests/portraits"
        : "";
  }
  const gen = Number(gfx.generation);
  if (Number.isFinite(gen) && gen > 0 && gen !== state.graphicsGeneration) {
    const hadPrev = state.graphicsGeneration > 0;
    state.graphicsGeneration = gen;
    if (hadPrev && state.meta) {
      const clubName = state.meta.club_name || "Moneyball Scout";
      const shortName = state.meta.club_short_name || clubName;
      const crestId = state.meta.club_img_id || state.meta.club_uid || "";
      els.clubCrest.src = clubImgUrl(crestId, shortName);
      state.tabulatorTable?.getRows().forEach((r) => r.reformat());
      if (els.shortlistDialog?.open) renderShortlist();
    }
  }
}

function showAppError(message, onRetry = null) {
  if (!appErrorBanner) return;
  appErrorBanner.innerHTML = "";
  const text = document.createElement("span");
  text.textContent = message;
  appErrorBanner.append(text);
  if (typeof onRetry === "function") {
    const retryBtn = document.createElement("button");
    retryBtn.type = "button";
    retryBtn.className = "btn-link";
    retryBtn.textContent = "Retry";
    retryBtn.style.marginInlineStart = "0.75rem";
    retryBtn.addEventListener("click", () => {
      clearAppError();
      onRetry();
    });
    appErrorBanner.append(retryBtn);
  }
  appErrorBanner.hidden = false;
}

function clearAppError() {
  if (!appErrorBanner) return;
  appErrorBanner.hidden = true;
  appErrorBanner.innerHTML = "";
}

function captureProfileOpener(player) {
  if (els.playerDialog?.open) return;
  const activeEl = document.activeElement;
  state.lastProfileOpener = {
    el: activeEl && activeEl !== document.body ? activeEl : null,
    uid: player?.uid || null,
    fromTable: Boolean(activeEl?.closest?.("#scouting-table")),
    fromShortlist: Boolean(activeEl?.closest?.("#shortlist-dialog")),
  };
}

function dismissStartupRestoreBanner() {
  if (isBootstrapping || isApplyingStartupView || !state.startupLastView) return;
  state.startupLastView = null;
  if (els.btnRestoreView) els.btnRestoreView.hidden = true;
}

function syncExportButtonStates() {
  if (els.btnExportCsv) {
    els.btnExportCsv.disabled = state.filtered.length === 0;
  }
  if (els.btnExportScatter) {
    const collapsed = Boolean(els.scatterBody?.hidden);
    const pointCount = state.lastScatterPointCount ?? state.filtered.length;
    els.btnExportScatter.disabled = collapsed || pointCount === 0;
  }
}

async function loadPosition(pos, season = state.season) {
  const key = `${season || "latest"}:${pos}`;
  if (state.cache.has(key)) return state.cache.get(key);
  const url = season ? `/seasons/${encodeURIComponent(season)}/data/${pos}.json` : `data/${pos}.json`;
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Failed loading ${url}`);
  const data = await res.json();
  state.cache.set(key, data);
  return data;
}

function openDialog(player, dataset, season = state.season) {
  captureProfileOpener(player);
  openPlayerDialog(player, dataset, season, loadPosition);
}

function playerLookupEntry(player, groups, hasStats) {
  return { player, groups, hasStats, nameKey: normalizeSearchText(player.name) };
}

async function readPlayerIndex(meta, season) {
  if (meta.has_player_search) {
    const url = season ? `/seasons/${encodeURIComponent(season)}/data/player_search.json` : "data/player_search.json";
    const res = await fetch(url);
    if (!res.ok) throw new Error("Failed to load the player index");
    const { fields, rows } = await res.json();
    return rows.map((row) => {
      const player = {};
      for (let i = 0; i < fields.length; i++) player[fields[i]] = row[i];
      return playerLookupEntry(player, player.position_groups, player.has_scouting_stats);
    });
  }

  const positions = await Promise.allSettled(Object.keys(POS_LABELS).map((pos) => loadPosition(pos, season)));
  const entries = new Map();
  for (const result of positions) {
    if (result.status !== "fulfilled") continue;
    const { players, position } = result.value;
    for (const player of players) {
      if (!player.name) continue;
      const entry = entries.get(player.uid);
      if (entry) entry.groups.push(position);
      else entries.set(player.uid, playerLookupEntry(player, [position], true));
    }
  }
  return [...entries.values()];
}

function ensurePlayerIndex() {
  if (state.playerIndex) return state.playerIndex;
  const index = { entries: null, failed: false };
  state.playerIndex = index;
  readPlayerIndex(state.meta, state.season).then((entries) => {
    index.entries = entries;
  }).catch(() => {
    index.failed = true;
  }).finally(() => {
    if (state.playerIndex !== index) return;
    const activeId = els.search.getAttribute("aria-activedescendant");
    const activeVal = activeId ? document.getElementById(activeId)?.dataset.value : null;
    renderSearchSuggestions();
    if (activeVal && !els.searchSuggestions.hidden) {
      const match = [...els.searchSuggestions.querySelectorAll('[role="option"]')].find(
        (opt) => opt.dataset.value === activeVal
      );
      if (match) {
        match.setAttribute("aria-selected", "true");
        els.search.setAttribute("aria-activedescendant", match.id);
      }
    }
    renderSquadProfiles();
  });
  return index;
}

function populateContractOptions() {
  const y = seasonEndYear();
  const prev = els.contract.value || "all";
  els.contract.innerHTML = [
    `<option value="all">Any Contract</option>`,
    `<option value="lte:${y}">Expiring &le; ${y}</option>`,
    `<option value="lte:${y + 1}">Expiring &le; ${y + 1}</option>`,
    `<option value="lte:${y + 2}">Expiring &le; ${y + 2}</option>`,
  ].join("");
  if ([...els.contract.options].some((o) => o.value === prev)) {
    els.contract.value = prev;
  } else {
    els.contract.value = "all";
  }
}

async function loadMeta(season = state.season) {
  const url = season ? `/seasons/${encodeURIComponent(season)}/data/meta.json` : "data/meta.json";
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Failed loading ${url}`);
  const meta = await res.json();
  if (season !== state.season) return;
  state.meta = meta;
  state.playerIndex = null;
  state.clubCatalogs = new WeakMap();
  const clubName = state.meta.club_name || "Moneyball Scout";
  const shortName = state.meta.club_short_name || clubName;
  const crestId = state.meta.club_img_id || state.meta.club_uid || "";
  els.clubCrest.src = clubImgUrl(crestId, shortName);
  els.clubCrest.alt = `${clubName} crest`;
  els.clubTitle.textContent = `${clubName} — Moneyball Scout`;
  formatSaveMetaText();
  if (state.meta.save_path && els.saveSelect && [...els.saveSelect.options].some((o) => o.value === state.meta.save_path)) {
    els.saveSelect.value = state.meta.save_path;
  }
  populateContractOptions();
  updateTabCounts();
}

function updateTabCounts() {
  const counts = state.meta?.positions;
  if (!counts) return;
  for (const tab of els.tabs) {
    const pos = tab.dataset.pos;
    const info = counts[pos];
    const badge = tab.querySelector(".tab-count");
    if (!badge) continue;
    const n = info?.total_450;
    if (Number.isFinite(n) && n > 0) {
      badge.textContent = n >= 1000 ? `${(n / 1000).toFixed(1)}k` : String(n);
      badge.hidden = false;
    } else {
      badge.hidden = true;
    }
  }
}

function populatePositionControls(dataset) {
  const samePosition = state.scoreConfig?.pos === dataset.position;
  const shouldRestoreDraft =
    !samePosition ||
    els.role.value === "__custom_draft__" ||
    state.scoreConfig?.roleSlug === "__custom_draft__";
  const savedDraft = shouldRestoreDraft
    ? state.customDrafts[dataset.position] ||
      (samePosition && state.scoreConfig?.roleSlug === "__custom_draft__" ? state.scoreConfig : null)
    : null;
  if (savedDraft) {
    state.customDrafts[dataset.position] = savedDraft;
    state.scoreConfig = savedDraft;
    refreshRoleSelectOptions(dataset, "__custom_draft__");
  } else {
    const prevRole = els.role.value;
    const validPrev =
      prevRole === "overall" ||
      Boolean(dataset.roles?.[prevRole]) ||
      (prevRole.startsWith("custom:") && (state.presets?.[dataset.position] || []).some((p) => `custom:${p.id}` === prevRole));
    const initialRole = validPrev ? prevRole : "overall";

    state.scoreConfig = buildScoreConfigFromRole(
      dataset,
      initialRole,
      initialRole.startsWith("custom:") ? null : state.scoreConfig?.method || "percentile"
    );
    refreshRoleSelectOptions(dataset, state.scoreConfig.roleSlug);
  }
  populateScatterAxes(dataset, samePosition);

  const hadBenchmarkOptions = els.benchmark.options.length > 0;
  const prevBenchmark = els.benchmark.value;
  const hullInPos = dataset.players.filter((p) => p.is_hull);
  const hullFallback = (state.meta?.hull_squad || []).filter((p) => !hullInPos.some((h) => h.uid === p.uid));
  const clubTag = state.meta?.club_short_name || "CLUB";
  els.benchmark.innerHTML = [
    `<option value="">None</option>`,
    ...hullInPos.map(
      (p) =>
        `<option value="${escapeHtml(p.uid)}">[${escapeHtml(clubTag)} ${escapeHtml(dataset.position)}] ${escapeHtml(
          playerName(p)
        )} (${p.minutes}m)</option>`
    ),
    ...hullFallback.map(
      (p) =>
        `<option value="${escapeHtml(p.uid)}">[${escapeHtml(clubTag)} · other pos] ${escapeHtml(playerName(p))} (${escapeHtml(
          p.positions
        )})</option>`
    ),
  ].join("");
  const hasPrevBenchmark =
    samePosition && hadBenchmarkOptions && [...els.benchmark.options].some((o) => o.value === prevBenchmark);
  if (hasPrevBenchmark) {
    els.benchmark.value = prevBenchmark;
  } else if (hullInPos.length > 0) {
    els.benchmark.value = hullInPos[0].uid;
  }
  populateTargetLeagueSelect(dataset);
}

function populateTargetLeagueSelect(dataset) {
  if (!els.targetLeague) return;
  const tiers = getDatasetLeagueTiers(dataset, state.meta);
  const trans = state.meta?.league_translation;
  const myLg = trans?.target_league || state.meta?.club_league || state.meta?.club_short_name || "My League";
  const myRepRaw =
    trans?.target_rep ??
    state.meta?.loaded_leagues?.[myLg]?.rep ??
    state.meta?.club_league_avg_rep ??
    state.meta?.club_reputation;
  const myRep = myRepRaw != null && Number.isFinite(Number(myRepRaw)) && Number(myRepRaw) > 0 ? Math.round(Number(myRepRaw)) : null;
  const defaultLabel = myRep != null ? `My League: ${myLg} (Rep ${myRep})` : `My League: ${myLg}`;

  const opts = [
    `<option value="">${escapeHtml(defaultLabel)}</option>`,
    ...tiers
      .filter((t) => t.league !== myLg)
      .map(
        (t) =>
          `<option value="${escapeHtml(t.league)}" data-rep="${escapeHtml(String(t.rep))}">${escapeHtml(t.league)} (Rep ${Math.round(
            t.rep
          )})</option>`
      ),
  ];
  els.targetLeague.innerHTML = opts.join("");
  const currentOverride = state.targetLeagueOverride?.league || "";
  if (currentOverride && [...els.targetLeague.options].some((o) => o.value === currentOverride)) {
    els.targetLeague.value = currentOverride;
  } else {
    els.targetLeague.value = "";
    state.targetLeagueOverride = null;
  }
}

function closeSearchSuggestions() {
  els.searchSuggestions.hidden = true;
  els.search.setAttribute("aria-expanded", "false");
  els.search.removeAttribute("aria-activedescendant");
}

function renderSearchSuggestions() {
  closeSearchSuggestions();
  if (els.btnClearSearch) els.btnClearSearch.hidden = !els.search.value;
  const query = normalizeSearchText(els.search.value);
  const dataset = activeDataset();
  if (!query || !dataset || document.activeElement !== els.search) return;

  const index = query.length >= 2 ? ensurePlayerIndex() : null;
  const visiblePlayers = new Set(state.filtered.map((player) => player.uid));
  const visibleClubs = new Set(state.filtered.map(clubNameOf));
  const candidates = index?.entries || dataset.players.map((player) => playerLookupEntry(player, [dataset.position], true));
  const names = candidates.filter((entry) => entry.nameKey.includes(query));
  const wordStart = ` ${query}`;
  const matchRank = (name) => (name === query ? 0 : name.startsWith(query) || name.includes(wordStart) ? 1 : 2);
  names.sort((a, b) => matchRank(a.nameKey) - matchRank(b.nameKey) ||
    Number(visiblePlayers.has(b.player.uid)) - Number(visiblePlayers.has(a.player.uid)) ||
    collator.compare(playerName(a.player), playerName(b.player)));
  const clubs = new Map();
  for (const info of getClubCatalog(dataset).values()) {
    const nameKey = normalizeSearchText(info.club);
    if (nameKey.includes(query)) clubs.set(info.key, { club: info.club, league: info.league, nameKey });
  }
  const suggestions = [
    ...names.slice(0, 5).map((entry) => ({ value: playerName(entry.player), detail: clubNameOf(entry.player), entry })),
    ...[...clubs.entries()]
      .sort((a, b) => matchRank(a[1].nameKey) - matchRank(b[1].nameKey) ||
        Number(visibleClubs.has(b[1].club)) - Number(visibleClubs.has(a[1].club)) || a[1].nameKey.length - b[1].nameKey.length ||
        collator.compare(a[1].club, b[1].club))
      .slice(0, 4).map(([clubKey, info]) => ({ value: info.club, detail: "Club", clubKey, league: info.league })),
  ];
  state.searchOptions = suggestions;
  const loadingIndex = Boolean(index && !index.entries && !index.failed);
  if (!suggestions.length && !loadingIndex) return;

  const rowsHtml = suggestions.map(({ value, detail }, index) => `
    <li id="search-suggestion-${index}" role="option" aria-selected="false" data-index="${index}" data-value="${escapeHtml(value)}">
      <span>${escapeHtml(value)}</span><small>${escapeHtml(detail)}</small>
    </li>
  `);
  if (loadingIndex) {
    rowsHtml.push(`<li class="search-loading-note" aria-disabled="true"><small>Loading full player index…</small></li>`);
  }
  els.searchSuggestions.innerHTML = rowsHtml.join("");
  const searchBottom = els.search.getBoundingClientRect().bottom;
  const avail = Math.max(140, window.innerHeight - searchBottom - 16);
  els.searchSuggestions.style.maxBlockSize = `min(20rem, ${avail}px)`;
  els.searchSuggestions.hidden = false;
  els.search.setAttribute("aria-expanded", "true");
}

function selectSearchSuggestion(option) {
  const selection = state.searchOptions[Number(option.dataset.index)];
  if (!selection) return;
  if (selection.entry) {
    closeSearchSuggestions();
    if (state.filtered.length === 0 && els.search.value) {
      els.search.value = "";
      refreshView();
    }
    openLookupProfile(selection.entry);
    return;
  }
  if (selection.clubKey) {
    if (state.filters.leagues.size > 0 && selection.league && !state.filters.leagues.has(selection.league)) {
      state.filters.leagues.add(selection.league);
    }
    state.filters.clubs.add(selection.clubKey);
    els.search.value = "";
    refreshView();
    closeSearchSuggestions();
    return;
  }
  els.search.value = selection.value;
  refreshView();
  closeSearchSuggestions();
}

async function openLookupProfile({ player, groups, hasStats }) {
  const request = ++state.profileRequest;
  const season = state.season;
  const group = groups.includes(state.pos) ? state.pos : groups[0];
  const dataset = hasStats && group ? await loadPosition(group, season).catch(() => null) : null;
  if (request !== state.profileRequest || season !== state.season || els.playerDialog.open) return;
  const scoutingRow = dataset?.players.find((row) => row.uid === player.uid);
  openDialog(scoutingRow || player, scoutingRow ? dataset : null, season);
}

function wireSearchSuggestions() {
  els.search.addEventListener("input", refreshView);
  els.btnClearSearch?.addEventListener("click", () => {
    els.search.value = "";
    refreshView();
    els.search.focus();
  });
  els.search.addEventListener("focus", renderSearchSuggestions);
  els.search.addEventListener("blur", closeSearchSuggestions);
  window.addEventListener("resize", () => {
    if (!els.searchSuggestions.hidden) renderSearchSuggestions();
  });
  els.searchSuggestions.addEventListener("mousedown", (event) => event.preventDefault());
  els.searchSuggestions.addEventListener("click", (event) => {
    const option = event.target.closest("[role='option']");
    if (option) selectSearchSuggestion(option);
  });
  els.search.addEventListener("keydown", (event) => {
    if (event.isComposing) return;
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      if (els.searchSuggestions.hidden) renderSearchSuggestions();
      if (els.searchSuggestions.hidden) return;
      const options = [...els.searchSuggestions.querySelectorAll('[role="option"]')];
      if (!options.length) return;
      event.preventDefault();
      const current = options.findIndex((option) => option.getAttribute("aria-selected") === "true");
      const step = event.key === "ArrowDown" ? 1 : -1;
      const next = current < 0 && step < 0 ? options.length - 1 : (current + step + options.length) % options.length;
      options[current]?.setAttribute("aria-selected", "false");
      options[next].setAttribute("aria-selected", "true");
      els.search.setAttribute("aria-activedescendant", options[next].id);
      options[next].scrollIntoView({ block: "nearest" });
    } else if (!els.searchSuggestions.hidden && event.key === "Escape") {
      event.preventDefault();
      closeSearchSuggestions();
    } else if (els.searchSuggestions.hidden && event.key === "Escape" && els.search.value) {
      event.preventDefault();
      els.search.value = "";
      refreshView();
    } else if (!els.searchSuggestions.hidden && event.key === "Enter") {
      const option = els.searchSuggestions.querySelector('[aria-selected="true"]');
      if (option) {
        event.preventDefault();
        selectSearchSuggestion(option);
      } else {
        closeSearchSuggestions();
      }
    }
  });
}

function renderSquadProfiles() {
  const dataset = activeDataset();
  if (!dataset) return;
  const hasLocation = state.filters.leagues.size || state.filters.clubs.size;
  const showSquad = !state.filtered.length && hasLocation && !dataset.players.some((p) => matchesLocation(p));
  const conflicts = getFilterRangeConflicts();
  const caps = describeActiveDefaultCaps();
  els.tableCountNote.textContent = state.filtered.length
    ? "Hold Shift + click column headers for multi-column sort"
    : conflicts.length
      ? `Conflicting bounds (${conflicts.join(" · ")}) — adjust min/max filters above.`
      : showSquad
        ? "No players in the selected clubs or leagues have enough league minutes for scouting in this position."
        : caps.length
          ? `No players match current filters (active caps: ${caps.join(", ")}). Try Reset Filters or relax bounds.`
          : "No players match the current scouting filters.";
  els.squadResults.hidden = !showSquad || !state.meta.has_player_search;
  if (els.squadResults.hidden) return;

  const index = ensurePlayerIndex();
  const query = normalizeSearchText(els.search.value);
  state.squadEntries = (index.entries || []).filter(({ player, groups }) =>
    groups.includes(dataset.position) && matchesLocation(player) && matchesSearch(player, query));
  state.squadEntries.sort((a, b) => collator.compare(clubNameOf(a.player), clubNameOf(b.player)) ||
    collator.compare(playerName(a.player), playerName(b.player)));
  renderSquadRows();
  if (!index.entries) {
    els.squadStatus.textContent = index.failed ? "Player profiles could not load." : "Loading player profiles…";
  }
}

function renderSquadRows() {
  const entries = state.squadEntries;
  const count = Math.min(entries.length, state.squadLimit);
  els.squadStatus.textContent = entries.length
    ? `${count.toLocaleString()} of ${entries.length.toLocaleString()} players in this position. Scouting limits apply to the stats table.`
    : "No squad profiles match this position and search.";
  els.squadPlayers.innerHTML = entries.slice(0, count).map(({ player }, index) => `
    <button type="button" class="player-link" data-index="${index}">
      ${escapeHtml(playerName(player))}
      <small class="subtitle">${escapeHtml(clubNameOf(player))} · ${escapeHtml(parsePlayerPositions(player.positions).join(", "))}</small>
    </button>
  `).join("");
  els.btnMoreSquad.hidden = entries.length <= count;
}

function formatPoolSummaryText(dataset, rows, baseline) {
  const repNote = datasetHasClubReputation(dataset) ? `rep ≥ ${els.minRep.value}` : "rep n/a";
  const pctMode = !baseline.isGlobal
    ? `Dynamic percentiles vs ${baseline.peerCount.toLocaleString()} peers (mins ≥ ${els.minMins.value}, ${repNote})`
    : `Global ≥${dataset.baseline_minutes || 900}m percentiles`;
  const clubLabel = state.meta?.club_short_name || "Managed Club";
  const hullCount = rows.reduce((acc, r) => acc + (r.is_hull ? 1 : 0), 0);
  const clubBreakdown = hullCount > 0 && els.includeHull.checked ? ` (incl. ${hullCount} ${clubLabel})` : "";
  const eliteNote = Number.isFinite(state.lastScatterEliteCount)
    ? ` · ${state.lastScatterEliteCount.toLocaleString()} in Elite Quadrant`
    : "";
  const omittedNote =
    Number.isFinite(state.lastScatterOmittedCount) && state.lastScatterOmittedCount > 0
      ? ` · ${state.lastScatterOmittedCount.toLocaleString()} omitted from scatter (missing axis data)`
      : "";
  return `${rows.length.toLocaleString()} targets matched${clubBreakdown}${eliteNote}${omittedNote} · ${pctMode} · ${clubLabel} highlighted in amber`;
}

function updatePoolSummaryAfterScatter(dataset) {
  if (!dataset || !lastPoolMeta || lastPoolMeta.dataset !== dataset) return;
  els.poolSummary.textContent = formatPoolSummaryText(dataset, lastPoolMeta.rows, lastPoolMeta.baseline);
  lastSuccessfulPoolSummary = els.poolSummary.textContent;
}

function refreshView() {
  const dataset = activeDataset();
  if (!dataset) return;

  const { rows, baseline } = computePoolRows(dataset, readScalarFilters(), matchesPlayer);
  rows.sort((a, b) => {
    const av = a.active_score;
    const bv = b.active_score;
    if (av == null && bv == null) return 0;
    if (av == null) return 1;
    if (bv == null) return -1;
    return bv - av;
  });
  state.filtered = rows;
  if (state.selectedCompareUids.size > 0) {
    const datasetUids = new Set(dataset.players.map((p) => p.uid));
    let changed = false;
    for (const uid of [...state.selectedCompareUids]) {
      if (!datasetUids.has(uid)) {
        state.selectedCompareUids.delete(uid);
        changed = true;
      }
    }
    if (changed) updateCompareSelectedButton();
  }
  state.squadLimit = SQUAD_PAGE_SIZE;
  lastPoolMeta = { dataset, rows, baseline };

  els.poolSummary.textContent = formatPoolSummaryText(dataset, rows, baseline);

  renderAllPopovers(dataset);
  renderActiveFilterChips(dataset, refreshView);
  persistLastViewSnapshot();
  renderSearchSuggestions();
  renderSquadProfiles();
  renderScatter(dataset, openDialog);
  syncExportButtonStates();
  updatePoolSummaryAfterScatter(dataset);
  return initOrUpdateTable(dataset, rows, openDialog);
}

function applyActiveTabUi(pos, focusTab = false) {
  els.tabs.forEach((t) => {
    const active = t.dataset.pos === pos;
    t.setAttribute("aria-selected", String(active));
    t.tabIndex = active ? 0 : -1;
    if (active) {
      document.getElementById("position-panel")?.setAttribute("aria-labelledby", t.id);
      if (focusTab) t.focus();
    }
  });
}

async function selectPosition(pos, focusTab = false) {
  if ((hasServerSeasonsApi && state.seasons.length === 0 && !state.meta) || (firstRunCta && !firstRunCta.hidden)) {
    state.pos = pos;
    state.selectedCompareUids.clear();
    updateCompareSelectedButton();
    applyActiveTabUi(pos, focusTab);
    els.poolSummary.textContent = "No scouting dataset built yet.";
    renderTableEmptyState("No scouting dataset built yet. Build the initial dataset above to begin.");
    syncExportButtonStates();
    return false;
  }
  const request = ++state.positionRequest;
  const prevPos = state.pos;
  const prevCompareUids = new Set(state.selectedCompareUids);
  state.pos = pos;
  state.selectedCompareUids.clear();
  updateCompareSelectedButton();
  applyActiveTabUi(pos, focusTab);

  els.tablist.setAttribute("aria-busy", "true");
  els.role.disabled = true;
  els.btnCustomizeScore.disabled = true;
  if (!isBootstrapping) {
    els.poolSummary.textContent = `Loading ${POS_LABELS[pos] || pos} scouting data...`;
  }
  try {
    const dataset = await loadPosition(pos, state.season);
    if (request !== state.positionRequest) return false;
    clearAppError();
    populatePositionControls(dataset);
    await refreshView();
    if (!isBootstrapping && !isApplyingUrlState) syncUrlFromState();
    return true;
  } catch (err) {
    if (request !== state.positionRequest) return false;
    if (prevPos !== pos && state.cache.has(`${state.season || "latest"}:${prevPos}`)) {
      state.pos = prevPos;
      state.selectedCompareUids = prevCompareUids;
      updateCompareSelectedButton();
      applyActiveTabUi(prevPos, focusTab);
      const prevDs = activeDataset();
      if (prevDs) {
        populatePositionControls(prevDs);
        await refreshView().catch(() => {});
      }
    } else {
      state.filtered = [];
      lastPoolMeta = null;
      syncExportButtonStates();
      els.poolSummary.textContent = `Error loading ${POS_LABELS[pos] || pos}: ${err.message}`;
      renderTableEmptyState(`Failed to load ${POS_LABELS[pos] || pos} data.`, () => selectPosition(pos, focusTab));
    }
    showAppError(`Failed to load ${POS_LABELS[pos] || pos} data: ${err.message}`, () => selectPosition(pos, focusTab));
    showToast(`Failed to load ${POS_LABELS[pos] || pos} data`);
    return false;
  } finally {
    if (request === state.positionRequest) {
      els.tablist.removeAttribute("aria-busy");
      els.role.disabled = false;
      els.btnCustomizeScore.disabled = false;
    }
  }
}

function wireEvents() {
  els.tablist.addEventListener("click", (ev) => {
    const tab = ev.target.closest('[role="tab"]');
    if (tab) selectPosition(tab.dataset.pos);
  });

  els.tablist.addEventListener("keydown", (ev) => {
    const idx = els.tabs.findIndex((t) => t.dataset.pos === state.pos);
    let next = idx;
    if (ev.key === "ArrowRight") next = (idx + 1) % els.tabs.length;
    else if (ev.key === "ArrowLeft") next = (idx - 1 + els.tabs.length) % els.tabs.length;
    else if (ev.key === "Home") next = 0;
    else if (ev.key === "End") next = els.tabs.length - 1;
    else return;
    ev.preventDefault();
    selectPosition(els.tabs[next].dataset.pos, true);
  });

  wireSearchSuggestions();
  for (const { id } of MIN_FILTERS) {
    els[id].addEventListener(els[id].tagName === "SELECT" ? "change" : "input", refreshView);
  }
  [
    els.minMins,
    els.contract,
    els.maxClause,
    els.maxInjuries,
    els.minRep,
    els.benchmark,
    els.dynamicPct,
    els.agePeerPct,
    els.shrinkRates,
    els.includeHull,
  ].forEach((el) => el?.addEventListener("change", refreshView));

  [els.maxAge, els.maxVal, els.maxWage].forEach((el) => {
    el?.addEventListener("change", () => {
      syncCustomBoundInputs();
      if (el.value === "__custom__") {
        const customMap = {
          "f-max-age": els.maxAgeCustom,
          "f-max-val": els.maxValCustom,
          "f-max-wage": els.maxWageCustom,
        };
        customMap[el.id]?.focus();
      }
      refreshView();
    });
  });
  [els.maxAgeCustom, els.maxValCustom, els.maxWageCustom].forEach((el) => {
    el?.addEventListener("input", refreshView);
  });

  els.role.addEventListener("change", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const val = els.role.value;
    if (val === "__custom_draft__") return;
    delete state.customDrafts[dataset.position];
    state.scoreConfig = buildScoreConfigFromRole(
      dataset,
      val,
      val.startsWith("custom:") ? null : state.scoreConfig?.method || "percentile"
    );
    refreshView();
    syncUrlFromState();
  });

  [els.scatterX, els.scatterY].forEach((el) => {
    el.addEventListener("change", () => {
      syncScatterPresetSelect(state.pos);
      if (els.scatterX.value && els.scatterX.value === els.scatterY.value) {
        showToast("X and Y axes are set to the same metric");
      }
      const dataset = activeDataset();
      if (dataset) {
        renderScatter(dataset, openDialog);
        updatePoolSummaryAfterScatter(dataset);
      }
      persistLastViewSnapshot();
    });
  });

  els.scatterPreset?.addEventListener("change", () => {
    const idx = els.scatterPreset.value;
    if (idx === "") return;
    const preset = (SCATTER_PRESETS[state.pos] || [])[Number(idx)];
    if (!preset) return;
    if ([...els.scatterX.options].some((o) => o.value === preset.x)) els.scatterX.value = preset.x;
    if ([...els.scatterY.options].some((o) => o.value === preset.y)) els.scatterY.value = preset.y;
    const dataset = activeDataset();
    if (dataset) {
      renderScatter(dataset, openDialog);
      updatePoolSummaryAfterScatter(dataset);
    }
    persistLastViewSnapshot();
  });

  els.btnSwapAxes?.addEventListener("click", () => {
    const prevX = els.scatterX.value;
    const prevY = els.scatterY.value;
    els.scatterX.value = prevY;
    els.scatterY.value = prevX;
    syncScatterPresetSelect(state.pos);
    const dataset = activeDataset();
    if (dataset) {
      renderScatter(dataset, openDialog);
      updatePoolSummaryAfterScatter(dataset);
    }
    persistLastViewSnapshot();
  });

  els.btnToggleFilters?.addEventListener("click", () => {
    setFiltersCollapsed(!els.filterGrid.hidden, true);
  });

  els.btnClearDefaults?.addEventListener("click", () => {
    clearDefaultCaps(refreshView);
    if (els.btnClearDefaults.hidden && (document.activeElement === els.btnClearDefaults || document.activeElement === document.body)) {
      els.btnToggleFilters?.focus?.();
    }
  });

  els.btnToggleScatter?.addEventListener("click", () => {
    setScatterCollapsed(!els.scatterBody.hidden, true);
  });

  els.btnSaveView?.addEventListener("click", () => {
    saveCurrentView(showToast);
    dismissStartupRestoreBanner();
  });
  els.btnUpdateView?.addEventListener("click", () => {
    updateSelectedView(showToast);
    dismissStartupRestoreBanner();
  });
  els.btnRenameView?.addEventListener("click", () => renameSelectedView(showToast));

  els.savedViewSelect?.addEventListener("change", async () => {
    const id = els.savedViewSelect.value;
    const hasSel = Boolean(id);
    if (els.btnDeleteView) els.btnDeleteView.disabled = !hasSel;
    if (els.btnUpdateView) els.btnUpdateView.disabled = !hasSel;
    if (els.btnRenameView) els.btnRenameView.disabled = !hasSel;
    if (!id) {
      if (els.viewNameInput) els.viewNameInput.value = "";
      return;
    }
    const view = (state.savedViews || []).find((v) => v.id === id);
    if (view) {
      if (els.viewNameInput) els.viewNameInput.value = view.name;
      await applyViewSnapshot(view, selectPosition, refreshView);
      dismissStartupRestoreBanner();
      syncUrlFromState();
      showToast(`Loaded view "${view.name}"`);
    }
  });

  els.btnDeleteView?.addEventListener("click", () => {
    const id = els.savedViewSelect?.value;
    if (!id) return;
    const views = state.savedViews || [];
    const targetIdx = views.findIndex((v) => v.id === id);
    const target = targetIdx >= 0 ? views[targetIdx] : null;
    state.savedViews = views.filter((v) => v.id !== id);
    saveSavedViews();
    renderSavedViewsSelect();
    if (target) {
      showToast(`Deleted view "${target.name}"`, {
        actionLabel: "Undo",
        onAction: () => {
          const cur = state.savedViews || [];
          if (!cur.some((v) => v.id === target.id)) {
            const restored = [...cur];
            restored.splice(Math.min(targetIdx, restored.length), 0, target);
            state.savedViews = restored;
            saveSavedViews();
          }
          renderSavedViewsSelect(target.id);
        },
      });
    }
  });

  els.btnRestoreView?.addEventListener("click", async () => {
    const snap = state.startupLastView;
    if (!snap) return;
    state.startupLastView = null;
    els.btnRestoreView.hidden = true;
    (els.savedViewSelect || els.btnToggleFilters)?.focus?.();
    isApplyingStartupView = true;
    try {
      await applyViewSnapshot(snap, selectPosition, refreshView);
      syncUrlFromState();
      showToast("Restored previous view");
    } finally {
      isApplyingStartupView = false;
    }
  });

  els.btnResetZoom?.addEventListener("click", resetScatterZoom);

  els.btnExportScatter.addEventListener("click", () => {
    if (els.scatterBody?.hidden || !(state.lastScatterPointCount ?? state.filtered.length)) {
      showToast("Scatter plot is empty or collapsed");
      return;
    }
    if (!state.scatterChart) return;
    const theme = getThemeColors();
    const dataUrl = state.scatterChart.getDataURL({
      type: "png",
      pixelRatio: 2,
      backgroundColor: theme.surface,
    });
    const a = document.createElement("a");
    a.href = dataUrl;
    a.download = `moneyball_scatter_${state.pos}.png`;
    a.click();
    showToast("Scatter PNG exported");
  });

  els.btnResetFilters.addEventListener("click", () => {
    resetAllFilters(refreshView);
    dismissStartupRestoreBanner();
  });
  els.squadPlayers.addEventListener("click", (event) => {
    const index = event.target.closest("[data-index]")?.dataset.index;
    const entry = state.squadEntries[Number(index)];
    if (entry) openLookupProfile(entry);
  });
  els.btnMoreSquad.addEventListener("click", () => {
    const firstNewIndex = state.squadLimit;
    state.squadLimit += SQUAD_PAGE_SIZE;
    renderSquadRows();
    els.squadPlayers.children[firstNewIndex]?.focus();
  });
  els.btnMoreClubs.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const firstNewIndex = state.clubOptionLimit;
    state.clubOptionLimit += CLUB_PAGE_SIZE;
    renderFacetOptions("clubs", dataset);
    FACETS.clubs.listbox.children[firstNewIndex]?.focus();
  });

  wirePopoverBehaviors({
    onRefresh: refreshView,
    onOpenColumnChooser: () => renderColumnChooser(refreshView),
  });
  wireScoreDialogEvents(refreshView, openDialog);

  if (els.targetLeague) {
    els.targetLeague.addEventListener("change", () => {
      const sel = els.targetLeague.selectedOptions?.[0];
      const lg = els.targetLeague.value;
      const rep = sel?.dataset?.rep ? Number(sel.dataset.rep) : NaN;
      if (lg && Number.isFinite(rep) && rep > 0) {
        state.targetLeagueOverride = { league: lg, rep };
      } else {
        state.targetLeagueOverride = null;
      }
      refreshView();
    });
  }

  if (els.btnRankProj) {
    els.btnRankProj.addEventListener("click", () => {
      const table = state.tabulatorTable;
      const dataset = activeDataset();
      if (!table || !dataset) return;
      const active = table.getSorters?.() || [];
      const isProjSorted = active.length === 1 && active[0].field === "proj_active_score" && active[0].dir === "desc";
      const nextField = isProjSorted ? "active_score" : "proj_active_score";
      const pos = dataset.position;
      if (state.colPrefs?.[pos]?.[nextField] === false) {
        state.colPrefs[pos][nextField] = true;
        saveColPrefs();
      }
      table.showColumn(nextField);
      updateColumnChooserBadge();
      table.setSort([{ column: nextField, dir: "desc" }]);
    });
  }

  if (els.btnTogglePcts) {
    const syncPctBtn = () => {
      const hidden = Boolean(state.uiPrefs?.hidePctPills);
      els.btnTogglePcts.setAttribute("aria-pressed", String(hidden));
      els.btnTogglePcts.textContent = hidden ? "Show %" : "Hide %";
    };
    syncPctBtn();
    els.btnTogglePcts.addEventListener("click", () => {
      state.uiPrefs.hidePctPills = !state.uiPrefs.hidePctPills;
      saveUiPrefs();
      syncPctBtn();
      const dataset = activeDataset();
      if (dataset) initOrUpdateTable(dataset, state.filtered, openDialog);
    });
  }

  if (els.btnExpandTable) {
    const syncExpandBtn = () => {
      const expanded = Boolean(state.uiPrefs?.tableExpanded);
      els.btnExpandTable.setAttribute("aria-pressed", String(expanded));
      els.btnExpandTable.textContent = expanded ? "Fixed Height" : "Expand Table";
    };
    syncExpandBtn();
    els.btnExpandTable.addEventListener("click", () => {
      state.uiPrefs.tableExpanded = !state.uiPrefs.tableExpanded;
      saveUiPrefs();
      syncExpandBtn();
      state.tabulatorTable?.setHeight?.(getTableHeight());
    });
  }

  els.btnCompareSelected?.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const picked = [...state.selectedCompareUids]
      .map((uid) => dataset.players.find((p) => p.uid === uid))
      .filter(Boolean);
    if (picked.length < 2) return;
    captureProfileOpener(picked[0]);
    openPlayerDialog(picked[0], dataset, state.season, loadPosition, {
      compareUid: picked[1].uid,
      extraComparePlayers: picked.slice(1),
    });
  });

  els.btnClearCompare?.addEventListener("click", () => {
    if (!state.selectedCompareUids.size) return;
    state.selectedCompareUids.clear();
    updateCompareSelectedButton();
    state.tabulatorTable?.getRows().forEach((r) => r.reformat());
    const nextFocus =
      els.scoutingTable?.querySelector(".row-compare-cb") || els.btnTogglePcts || els.btnColumnChooser;
    nextFocus?.focus?.();
  });

  document.addEventListener("keydown", (ev) => {
    if (ev.metaKey || ev.ctrlKey || ev.altKey) return;
    const target = ev.target;
    const inEditable = target && target.closest("input, textarea, select, [contenteditable='true']");
    if (els.playerDialog.open) {
      if (!inEditable && ev.key === "ArrowLeft") {
        ev.preventDefault();
        stepPlayerDialog(-1, loadPosition);
      } else if (!inEditable && ev.key === "ArrowRight") {
        ev.preventDefault();
        stepPlayerDialog(1, loadPosition);
      }
      return;
    }
    if (document.querySelector("dialog[open]") || inEditable) return;
    if (ev.key === "/") {
      ev.preventDefault();
      document.querySelectorAll("[popover]:popover-open:not(#toast-region)").forEach((pop) => {
        try {
          pop.hidePopover?.();
        } catch {}
      });
      if (els.filterGrid?.hidden) setFiltersCollapsed(false, true);
      els.search.focus();
      els.search.select();
    } else if (ev.key === "?") {
      ev.preventDefault();
      if (els.popShortcuts?.matches?.(":popover-open")) {
        els.popShortcuts.hidePopover?.();
      } else {
        els.popShortcuts?.showPopover?.();
      }
    }
  });

  enableLightDismissFallback(els.playerDialog);
  enableLightDismissFallback(els.shortlistDialog);
  [els.playerDialog, els.shortlistDialog, els.scoreDialog].forEach((dlg) => {
    dlg?.addEventListener("close", () => {
      if (els.toastRegion && dlg.contains(els.toastRegion)) {
        const wasOpen = (() => {
          try {
            return els.toastRegion.matches(":popover-open");
          } catch {
            return false;
          }
        })();
        document.body.append(els.toastRegion);
        if (wasOpen && typeof els.toastRegion.showPopover === "function") {
          try {
            els.toastRegion.showPopover();
          } catch {
            // Ignore popover support differences
          }
        }
      }
    });
  });
  els.dialogCloseBtn.addEventListener("click", () => els.playerDialog.close());
  els.shortlistCloseBtn.addEventListener("click", () => els.shortlistDialog.close());

  els.playerDialog.addEventListener("close", () => {
    state.dialogOpenToken += 1;
    state.activeProfile = null;
    state.activeComparePlayers = [];
    if (state.radarChart) {
      state.radarChart.dispose();
      state.radarChart = null;
    }
    if (state.progressionChart) {
      state.progressionChart.dispose();
      state.progressionChart = null;
    }
    const opener = state.lastProfileOpener;
    state.lastProfileOpener = null;
    requestAnimationFrame(() => {
      if (els.playerDialog.open) return;
      // Preserve intentional focus moves made right after dialog close (e.g. focusing #f-search before rAF).
      const active = document.activeElement;
      if (
        active &&
        active.isConnected &&
        active !== document.body &&
        active !== document.documentElement &&
        active.tagName !== "DIALOG" &&
        !els.playerDialog.contains(active)
      ) {
        return;
      }
      if (opener?.fromTable && opener.uid && state.tabulatorTable) {
        const rowEl = findTableRow(opener.uid)?.getElement?.();
        const link = rowEl?.querySelector?.(".player-link");
        if (link) {
          link.focus();
          return;
        }
      }
      if (opener?.fromShortlist) {
        if (els.shortlistDialog?.open) {
          if (opener.el?.isConnected) opener.el.focus();
          else (els.shortlistSearch || els.shortlistCloseBtn)?.focus?.();
          return;
        }
        els.btnShortlistView?.focus?.();
        return;
      }
      if (opener?.el?.isConnected) {
        opener.el.focus();
      }
    });
  });

  els.dialogCopyName.addEventListener("click", () => {
    const player = state.activeProfile?.player;
    if (player?.name) copyPlayerName(player, els.dialogCopyName);
  });
  els.dialogPinCompare?.addEventListener("click", () => {
    const profile = state.activeProfile;
    if (!profile?.dataset) return;
    const { player, dataset } = profile;
    if (state.pinnedCompare?.uid === player.uid) {
      state.pinnedCompare = null;
      els.dialogPinCompare.textContent = "Pin Compare";
      els.dialogPinCompare.setAttribute("aria-pressed", "false");
      showToast("Unpinned comparison player");
    } else {
      state.pinnedCompare = { uid: player.uid, position: dataset.position, player };
      els.dialogPinCompare.textContent = "Unpin Compare";
      els.dialogPinCompare.setAttribute("aria-pressed", "true");
      showToast(`Pinned ${playerName(player)} for radar comparison`);
    }
  });
  els.dialogPrevPlayer?.addEventListener("click", () => stepPlayerDialog(-1, loadPosition));
  els.dialogNextPlayer?.addEventListener("click", () => stepPlayerDialog(1, loadPosition));
  els.dialogShortlistBtn.addEventListener("click", () => {
    const profile = state.activeProfile;
    if (!profile) return;
    const { player, dataset, season } = profile;
    const saved = toggleRowShortlist(player, dataset?.position || "", season);
    els.dialogShortlistBtn.textContent = saved ? "Remove from Shortlist" : "Add to Shortlist";
    reformatTableRow(player.uid);
    if (els.shortlistDialog.open) renderShortlist();
  });

  els.seasonSelect.addEventListener("change", async () => {
    const prevSeason = state.season;
    const season = els.seasonSelect.value || null;
    state.season = season;
    state.playerIndex = null;
    state.targetLeagueOverride = null;
    els.seasonSelect.disabled = true;
    els.poolSummary.textContent = `Loading season ${season || ""}...`;
    let selectPosFailed = false;
    try {
      await loadMeta(season);
      if (season !== state.season) return;
      const ok = await selectPosition(state.pos);
      if (!ok && season === state.season) {
        selectPosFailed = true;
        throw new Error(`Could not load ${POS_LABELS[state.pos] || state.pos} for ${season || "season"}`);
      }
      clearAppError();
      if (!isApplyingUrlState) syncUrlFromState();
    } catch (err) {
      if (season !== state.season) return;
      state.season = prevSeason;
      state.playerIndex = null;
      if (prevSeason && [...els.seasonSelect.options].some((o) => o.value === prevSeason)) {
        els.seasonSelect.value = prevSeason;
      }
      if (prevSeason) {
        await loadMeta(prevSeason).catch(() => {});
        await selectPosition(state.pos).catch(() => {});
      }
      if (!selectPosFailed) {
        showAppError(`Failed loading season ${season || ""}: ${err.message}`, () => {
          if (season && [...els.seasonSelect.options].some((o) => o.value === season)) {
            els.seasonSelect.value = season;
          }
          els.seasonSelect.dispatchEvent(new Event("change"));
        });
        showToast(`Failed loading season ${season || ""}`);
      }
    } finally {
      els.seasonSelect.disabled = false;
    }
  });

  els.btnRefreshSave.addEventListener("click", () => {
    refreshFromSave(els.saveSelect.value || null);
  });
  btnFirstRunBuild?.addEventListener("click", () => {
    refreshFromSave(els.saveSelect?.value || null);
  });
  els.saveSelect.addEventListener("change", () => {
    const selected = els.saveSelect.value;
    const isPendingDiff = Boolean(selected && state.meta?.save_path && selected !== state.meta.save_path);
    updateStaleSaveIndicator(newestSaveStale, isPendingDiff);
    if (isPendingDiff) {
      showToast("Save selected — click Refresh Save to load it");
    }
  });

  els.btnShortlistView.addEventListener("click", () => {
    renderShortlist();
    els.shortlistDialog.showModal();
    refreshShortlistDatasets(loadPosition);
  });
  els.shortlistSearch?.addEventListener("input", renderShortlist);
  els.shortlistPosition.addEventListener("change", renderShortlist);
  els.shortlistSort?.addEventListener("change", renderShortlist);
  els.shortlistBody.addEventListener("change", (event) => {
    const cb = event.target.closest(".shortlist-compare-cb");
    if (!cb) return;
    const uid = cb.dataset.uid;
    if (!uid) return;
    if (cb.checked) {
      if (state.shortlistCompareUids.size >= 4) {
        cb.checked = false;
        showToast("Select up to 4 players to compare");
        return;
      }
      state.shortlistCompareUids.add(uid);
    } else {
      state.shortlistCompareUids.delete(uid);
    }
    const firstUid = [...state.shortlistCompareUids][0];
    const lockedPos = firstUid ? state.shortlist[firstUid]?.pos_group || "" : "";
    els.shortlistBody.querySelectorAll(".shortlist-compare-cb").forEach((box) => {
      const boxUid = box.dataset.uid;
      const entry = boxUid ? state.shortlist[boxUid] : null;
      const posMismatch = Boolean(lockedPos && !box.checked && entry?.pos_group !== lockedPos);
      box.disabled = !entry?.pos_group || posMismatch;
      box.title = posMismatch ? `Only ${lockedPos} players can be compared together` : "Select to compare";
    });
    updateShortlistCompareButton();
  });
  els.btnShortlistClearCompare?.addEventListener("click", () => {
    if (!state.shortlistCompareUids.size) return;
    state.shortlistCompareUids.clear();
    renderShortlist();
    (els.shortlistSearch || els.shortlistCloseBtn)?.focus?.();
  });
  els.btnShortlistCompare?.addEventListener("click", async () => {
    const picked = [...state.shortlistCompareUids]
      .map((uid) => state.shortlist[uid])
      .filter((p) => p && p.pos_group);
    if (picked.length < 2) return;
    const primary = picked[0];
    const samePos = picked.filter((p) => p.pos_group === primary.pos_group);
    if (samePos.length < 2) {
      showToast("Select players in the same position group to compare");
      return;
    }
    const dataset = await loadPosition(primary.pos_group, state.season).catch(() => null);
    if (!dataset) return;
    const primaryRow = dataset.players.find((r) => r.uid === primary.uid);
    const extraRows = samePos
      .slice(1)
      .map((s) => dataset.players.find((r) => r.uid === s.uid))
      .filter(Boolean);
    if (!primaryRow || !extraRows.length) {
      showToast("Selected players unavailable in current season");
      return;
    }
    captureProfileOpener(primaryRow);
    openPlayerDialog(primaryRow, dataset, state.season, loadPosition, {
      compareUid: extraRows[0].uid,
      extraComparePlayers: extraRows,
    });
  });
  els.shortlistBody.addEventListener("input", (event) => {
    const noteInput = event.target.closest(".shortlist-note-input");
    if (!noteInput) return;
    const itemEl = noteInput.closest("[data-uid]");
    const uid = itemEl?.dataset.uid;
    if (!uid || !state.shortlist[uid]) return;
    state.shortlist[uid].note = noteInput.value;
    saveShortlist();
    reformatTableRow(uid);
    const savedBadge = itemEl.querySelector(".shortlist-note-saved");
    if (savedBadge) {
      savedBadge.hidden = false;
      clearTimeout(savedBadge._timer);
      savedBadge._timer = setTimeout(() => {
        if (savedBadge.isConnected) savedBadge.hidden = true;
      }, 1500);
    }
  });
  els.shortlistBody.addEventListener("click", (event) => {
    const button = event.target.closest("button[data-action]");
    if (!button) return;
    const player = state.shortlist[button.closest("[data-uid]")?.dataset.uid];
    if (!player) return;
    if (button.dataset.action === "profile") {
      captureProfileOpener(player);
      openShortlistedPlayer(player, button, loadPosition);
    } else if (button.dataset.action === "copy-name") copyPlayerName(player, button);
    else if (button.dataset.action === "remove") {
      const prevEntry = { ...player };
      delete state.shortlist[player.uid];
      state.shortlistCompareUids.delete(player.uid);
      saveShortlist();
      window.dispatchEvent(new Event("moneyball:shortlist-changed"));
      renderShortlist();
      reformatTableRow(player.uid);
      showToast(`Removed ${playerName(prevEntry)} from shortlist`, {
        actionLabel: "Undo",
        onAction: () => {
          state.shortlist[prevEntry.uid] = prevEntry;
          saveShortlist();
          window.dispatchEvent(new Event("moneyball:shortlist-changed"));
          if (els.shortlistDialog.open) renderShortlist();
          reformatTableRow(prevEntry.uid);
        },
      });
    }
  });
  els.btnClearShortlist.addEventListener("click", () => {
    const prev = { ...state.shortlist };
    const count = Object.keys(prev).length;
    if (!count) return;
    state.shortlist = {};
    saveShortlist();
    window.dispatchEvent(new Event("moneyball:shortlist-changed"));
    renderShortlist();
    state.tabulatorTable?.getRows().forEach((r) => r.reformat());
    showToast(`Cleared ${count} shortlisted player${count > 1 ? "s" : ""}`, {
      actionLabel: "Undo",
      onAction: () => {
        state.shortlist = { ...prev, ...state.shortlist };
        saveShortlist();
        window.dispatchEvent(new Event("moneyball:shortlist-changed"));
        if (els.shortlistDialog.open) renderShortlist();
        state.tabulatorTable?.getRows().forEach((r) => r.reformat());
      },
    });
  });

  let shortlistScatterRaf = null;
  window.addEventListener("moneyball:shortlist-changed", () => {
    if (shortlistScatterRaf) cancelAnimationFrame(shortlistScatterRaf);
    shortlistScatterRaf = requestAnimationFrame(() => {
      const dataset = activeDataset();
      if (dataset) renderScatter(dataset, openDialog);
    });
  });

  els.btnExportCsv.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const exportRows = state.tabulatorTable ? state.tabulatorTable.getData("active") : state.filtered;
    const visibleCols = state.tabulatorTable
      ? state.tabulatorTable.getColumns().filter((c) => c.isVisible() && c.getField())
      : [];
    const visibleFields = visibleCols.length ? visibleCols.map((c) => c.getField()) : null;
    const headerLabels = visibleCols.length
      ? Object.fromEntries(visibleCols.map((c) => [c.getField(), c.getDefinition().title || c.getField()]))
      : null;
    downloadCsv(exportRows, `moneyball_scout_${state.pos}.csv`, dataset, visibleFields, headerLabels);
  });

  els.btnExportShortlist.addEventListener("click", () => {
    const items = filteredShortlist();
    if (!items.length) {
      showToast("No shortlisted players to export");
      return;
    }
    const cols = ["name", "club", "league", "nation", "foot", "age", "positions", "pos_group", "minutes", "avg_rating", "active_score", "value", "wage", "contract_end", "note"];
    const escapeCsv = (v) => {
      const s = String(v ?? "");
      return s.includes(",") || s.includes('"') || s.includes("\n") ? `"${s.replaceAll('"', '""')}"` : s;
    };
    const headerNames = cols.map((c) => resolveCsvHeaderLabel(c));
    const lines = [
      headerNames.map(escapeCsv).join(","),
      ...items.map((r) => cols.map((c) => escapeCsv(r[c])).join(",")),
    ];
    const blob = new Blob([lines.join("\n")], { type: "text/csv;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = url;
    a.download = "moneyball_shortlist.csv";
    a.click();
    URL.revokeObjectURL(url);
    showToast("Shortlist CSV exported");
  });

  const redrawTheme = () => {
    const dataset = activeDataset();
    if (!dataset) return;
    renderScatter(dataset, openDialog);
    if (els.playerDialog.open && state.activeProfile?.dataset) {
      els.dialogCompareSelect.onchange();
      if (!els.progressionChart.hidden) {
        const { player, dataset: profileDataset, season } = state.activeProfile;
        renderPlayerProgression(player, profileDataset.position, season, state.dialogOpenToken, loadPosition, state.activeComparePlayers || []);
      }
    }
    state.tabulatorTable?.redraw(true);
  };

  const COLOR_SCHEME_KEY = "fm27_moneyball_color_scheme";
  const mq = window.matchMedia("(prefers-color-scheme: dark)");
  mq.addEventListener("change", redrawTheme);

  const metaScheme = document.querySelector('meta[name="color-scheme"]');
  els.btnThemeToggle?.addEventListener("click", () => {
    const target = isDarkColorScheme() ? "light" : "dark";
    const systemScheme = mq.matches ? "dark" : "light";
    if (target === systemScheme) {
      try {
        localStorage.removeItem(COLOR_SCHEME_KEY);
      } catch {}
      if (metaScheme) metaScheme.content = "light dark";
    } else {
      try {
        localStorage.setItem(COLOR_SCHEME_KEY, target);
      } catch {}
      if (metaScheme) metaScheme.content = target;
    }
    redrawTheme();
  });

  window.addEventListener("storage", (ev) => {
    if (ev.key !== COLOR_SCHEME_KEY || !metaScheme) return;
    metaScheme.content = ev.newValue === "light" || ev.newValue === "dark" ? ev.newValue : "light dark";
    redrawTheme();
  });

  window.addEventListener("popstate", async () => {
    if (!state.meta) return;
    const params = new URLSearchParams(window.location.search);
    const latestSeason = state.seasons?.[0]?.season || state.meta?.season || null;
    const reqSeason = params.get("season");
    const targetSeason =
      reqSeason && state.seasons.some((s) => s.season === reqSeason) ? reqSeason : latestSeason;
    const reqPos = params.get("pos");
    const targetPos = reqPos && POS_LABELS[reqPos] ? reqPos : "ST";
    const reqRole = params.get("role") || "overall";
    isApplyingUrlState = true;
    try {
      let seasonChanged = false;
      if (targetSeason && targetSeason !== state.season) {
        seasonChanged = true;
        state.season = targetSeason;
        state.playerIndex = null;
        if ([...els.seasonSelect.options].some((o) => o.value === targetSeason)) {
          els.seasonSelect.value = targetSeason;
        }
        await loadMeta(targetSeason);
      }
      if (seasonChanged || targetPos !== state.pos || !activeDataset()) {
        await selectPosition(targetPos);
      }
      const ds = activeDataset();
      if (ds && [...els.role.options].some((o) => o.value === reqRole) && els.role.value !== reqRole) {
        delete state.customDrafts[ds.position];
        state.scoreConfig = buildScoreConfigFromRole(
          ds,
          reqRole,
          reqRole.startsWith("custom:") ? null : state.scoreConfig?.method || "percentile"
        );
        refreshRoleSelectOptions(ds, state.scoreConfig.roleSlug);
        await refreshView();
      }
    } finally {
      isApplyingUrlState = false;
    }
  });
}

function setRefreshButtonLabel(text, srDetail = "", ariaLabel = "") {
  if (!els.btnRefreshSave) return;
  els.btnRefreshSave.textContent = "";
  els.btnRefreshSave.append(document.createTextNode(text));
  if (srDetail) {
    const sr = document.createElement("span");
    sr.className = "sr-only";
    sr.textContent = ` ${srDetail}`;
    els.btnRefreshSave.append(sr);
  }
  if (ariaLabel) els.btnRefreshSave.setAttribute("aria-label", ariaLabel);
  else els.btnRefreshSave.removeAttribute("aria-label");
}

function updateStaleSaveIndicator(isStale, pendingSelected = false) {
  if (!els.btnRefreshSave) return;
  const stale = Boolean(isStale);
  newestSaveStale = stale;
  const pendingDiff = Boolean(
    pendingSelected ||
      (els.saveSelect?.value && state.meta?.save_path && els.saveSelect.value !== state.meta.save_path)
  );
  els.btnRefreshSave.classList.toggle("is-pending", stale || pendingDiff);
  if (pendingDiff) {
    els.btnRefreshSave.title = "Selected save staged — click Refresh Save to rebuild";
  } else if (stale) {
    els.btnRefreshSave.title = "Newer FM27 save detected on disk — click to refresh";
  } else {
    els.btnRefreshSave.title = "Rebuild scouting data from selected FM27 save";
  }
  if (!els.btnRefreshSave.disabled) {
    if (pendingDiff) {
      setRefreshButtonLabel("Refresh Save •", "(selected save pending)", "Refresh Save (selected save pending)");
    } else if (stale) {
      setRefreshButtonLabel("Refresh Save •", "(newer save available)", "Refresh Save (newer save available)");
    } else {
      setRefreshButtonLabel("Refresh Save");
    }
  }
}

function syncSaveSelectOptions(saves, isStale = newestSaveStale) {
  if (!els.saveSelect) return;
  const list = Array.isArray(saves) ? saves : [];
  if (list.length) {
    const prevSave = els.saveSelect.value;
    els.saveSelect.innerHTML = list
      .map((s) => `<option value="${escapeHtml(s.path)}">${escapeHtml(s.name)} (${escapeHtml(s.modified)})</option>`)
      .join("");
    const userStagedDifferent = Boolean(
      prevSave &&
        state.meta?.save_path &&
        prevSave !== state.meta.save_path &&
        list.some((s) => s.path === prevSave)
    );
    const preferred = userStagedDifferent
      ? prevSave
      : isStale
        ? list[0].path
        : state.meta?.save_path && list.some((s) => s.path === state.meta.save_path)
          ? state.meta.save_path
          : prevSave;
    if (preferred && list.some((s) => s.path === preferred)) {
      els.saveSelect.value = preferred;
    }
  } else {
    els.saveSelect.innerHTML = `<option value="">No .fm saves found</option>`;
  }
  if (btnFirstRunBuild && firstRunCta && !firstRunCta.hidden) {
    btnFirstRunBuild.disabled = !list.length;
  }
}

function renderServerControls(status) {
  syncGraphicsStatus(status);
  state.seasons = status.seasons || [];
  if (state.seasons.length) {
    els.seasonSelect.innerHTML = state.seasons
      .map(
        (s) =>
          `<option value="${escapeHtml(s.season)}">${escapeHtml(s.season)} (${escapeHtml(s.in_game_date || "")})</option>`
      )
      .join("");
    if (!state.season || !state.seasons.some((s) => s.season === state.season)) {
      state.season = status.latest_season || state.seasons[0].season;
    }
    els.seasonSelect.value = state.season;
  } else {
    els.seasonSelect.innerHTML = `<option value="">No built seasons</option>`;
  }

  syncSaveSelectOptions(status.saves || [], Boolean(status.newest_save_stale));
  updateStaleSaveIndicator(status.newest_save_stale);
}

function formatBuildProgressLabel(status, secs, background = false) {
  const stageLabels = {
    queued: "Queued save build",
    reading_save: "Reading .fm save",
  };
  const stageText = stageLabels[status?.stage] || (background ? "Refreshing FM27 save in background" : "Reading FM27 save and updating season archive");
  const target = status?.target_save ? ` (${status.target_save})` : "";
  const timeNote = secs > 0 ? ` (${secs}s)` : "";
  return {
    btn: secs > 0 ? `Reading .fm save (${secs}s)...` : "Reading .fm save...",
    banner: `${stageText}${target}${timeNote}…`,
  };
}

async function pollBuildUntilDone(initialStatus, onProgress = null) {
  let latest = initialStatus;
  onProgress?.(latest);
  const deadline = Date.now() + 300_000;
  while (latest.building) {
    if (Date.now() > deadline) {
      throw new Error("Timed out waiting for save build");
    }
    await new Promise((resolve) => setTimeout(resolve, 600));
    const res = await fetch("/api/status");
    if (!res.ok) throw new Error(`Status check failed (HTTP ${res.status})`);
    latest = await res.json();
    onProgress?.(latest);
  }
  if (latest.last_error) {
    throw new Error(latest.last_error);
  }
  return latest;
}

async function refreshFromSave(savePath = null, options = {}) {
  const background = Boolean(options?.background);
  const prevPoolSummary = els.poolSummary.textContent;
  let latestStatus = null;
  els.btnRefreshSave.disabled = true;
  if (btnFirstRunBuild) btnFirstRunBuild.disabled = true;
  if (els.saveSelect) els.saveSelect.disabled = true;
  if (els.seasonSelect) els.seasonSelect.disabled = true;
  els.btnRefreshSave.classList.add("is-loading");
  const startedAt = Date.now();
  const updateRefreshLabel = () => {
    const secs = Math.floor((Date.now() - startedAt) / 1000);
    const labels = formatBuildProgressLabel(latestStatus, secs, background);
    els.btnRefreshSave.textContent = labels.btn;
    if (els.refreshBannerText) {
      els.refreshBannerText.textContent = labels.banner;
    }
  };
  updateRefreshLabel();
  const timer = setInterval(updateRefreshLabel, 1000);
  if (els.refreshBanner) {
    els.refreshBanner.hidden = false;
  }
  if (!background) {
    els.poolSummary.textContent = "Reading current FM27 save and updating season archive...";
  }
  const applyBuiltData = async (statusData) => {
    state.cache.clear();
    state.careerHistoryCache.clear();
    state.season = statusData.latest_season || state.season;
    renderServerControls(statusData);
    if (firstRunCta) firstRunCta.hidden = true;
    await loadMeta(state.season);
    await selectPosition(state.pos);
    clearAppError();
  };
  try {
    const res = await fetch("/api/refresh", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ save_path: savePath }),
    });
    let data = await res.json();
    latestStatus = data;
    updateRefreshLabel();
    if (!res.ok || data.error) {
      throw new Error(data.error || `HTTP ${res.status}`);
    }
    if (data.reason === "already_building") {
      showToast("A save build is already in progress — waiting for it to finish");
      data = await pollBuildUntilDone(data, (st) => {
        latestStatus = st;
        updateRefreshLabel();
      });
      latestStatus = data;
      await applyBuiltData(data);
      const builtDifferent = Boolean(savePath && state.meta?.save_path && savePath !== state.meta.save_path);
      showToast(
        builtDifferent
          ? "Active build finished — click Refresh Save to load selected save"
          : "Save refreshed"
      );
      return !builtDifferent;
    }
    if (res.status === 202 || data.building) {
      data = await pollBuildUntilDone(data, (st) => {
        latestStatus = st;
        updateRefreshLabel();
      });
      latestStatus = data;
    }
    if (background && activeDataset()) {
      renderServerControls(data);
      showToast("Refreshed save data ready", {
        duration: 15000,
        actionLabel: "Load Now",
        onAction: () => {
          applyBuiltData(data)
            .then(() => showToast("Loaded refreshed save data"))
            .catch((e) => showAppError(`Failed loading refreshed save: ${e.message}`));
        },
      });
      return true;
    }
    await applyBuiltData(data);
    showToast("Save refreshed");
    return true;
  } catch (err) {
    if (!background) {
      els.poolSummary.textContent =
        activeDataset() && lastSuccessfulPoolSummary ? lastSuccessfulPoolSummary : prevPoolSummary;
    }
    showAppError(`Save refresh failed: ${err.message}`);
    showToast(`Save refresh failed: ${err.message}`);
    return false;
  } finally {
    clearInterval(timer);
    if (els.refreshBanner) els.refreshBanner.hidden = true;
    els.btnRefreshSave.classList.remove("is-loading");
    els.btnRefreshSave.disabled = false;
    if (btnFirstRunBuild) btnFirstRunBuild.disabled = !els.saveSelect?.value;
    if (els.saveSelect) els.saveSelect.disabled = false;
    if (els.seasonSelect) els.seasonSelect.disabled = false;
    const resolvedStale =
      typeof latestStatus?.newest_save_stale === "boolean" ? latestStatus.newest_save_stale : newestSaveStale;
    updateStaleSaveIndicator(resolvedStale);
  }
}

let lastStatusPoll = 0;
function wireStaleSaveCheck() {
  const checkStatus = async () => {
    if (document.hidden || els.btnRefreshSave?.disabled) return;
    const now = Date.now();
    if (now - lastStatusPoll < 10_000) return;
    lastStatusPoll = now;
    try {
      const res = await fetch("/api/status");
      if (!res.ok) return;
      const status = await res.json();
      syncGraphicsStatus(status);
      syncSaveSelectOptions(status.saves || [], Boolean(status.newest_save_stale));
      updateStaleSaveIndicator(status.newest_save_stale);
    } catch {
      // Static fallback
    }
  };
  window.addEventListener("focus", checkStatus);
  document.addEventListener("visibilitychange", () => {
    if (!document.hidden) checkStatus();
  });
}

async function init() {
  saveShortlist();
  renderSavedViewsSelect();
  syncPanelCollapseStates();
  wireEvents();

  let serverStatus = null;
  try {
    const statusRes = await fetch("/api/status");
    if (statusRes.ok) serverStatus = await statusRes.json();
  } catch {
    // Static fallback without server API
  }

  if (serverStatus) {
    hasServerSeasonsApi = true;
    renderServerControls(serverStatus);
  } else {
    document.querySelectorAll(".server-only").forEach((el) => {
      el.hidden = true;
    });
  }
  wireStaleSaveCheck();

  const params = new URLSearchParams(window.location.search);
  const urlSeason = params.get("season");
  const urlPos = params.get("pos");
  const urlRole = params.get("role");
  const hasUrlViewParams = Boolean(urlSeason || urlPos || urlRole);
  const shouldAutoRefresh = params.get("auto_refresh") === "1" && serverStatus?.newest_save_stale;
  if (params.has("auto_refresh")) {
    params.delete("auto_refresh");
    const qs = params.toString();
    const cleanUrl = `${window.location.pathname}${qs ? `?${qs}` : ""}${window.location.hash}`;
    window.history.replaceState(null, "", cleanUrl);
  }

  if (serverStatus && (!serverStatus.seasons || serverStatus.seasons.length === 0)) {
    isBootstrapping = false;
    state.startupLastView = null;
    if (firstRunCta) firstRunCta.hidden = false;
    const hasSaves = Boolean(serverStatus.saves?.length);
    if (firstRunSaveNote) {
      firstRunSaveNote.textContent = hasSaves
        ? `Ready to build scouting data from ${serverStatus.saves[0].name}.`
        : "No .fm save files found in Football Manager 27 games folder.";
    }
    if (btnFirstRunBuild) btnFirstRunBuild.disabled = !hasSaves;
    els.poolSummary.textContent = "No scouting dataset built yet.";
    renderTableEmptyState("No scouting dataset built yet. Build the initial dataset above to begin.");
    syncExportButtonStates();
    if (shouldAutoRefresh) {
      refreshFromSave(serverStatus.saves?.[0]?.path || null, { background: true });
    }
    return;
  }

  if (urlSeason && serverStatus?.seasons?.some((s) => s.season === urlSeason)) {
    state.season = urlSeason;
    if (els.seasonSelect) els.seasonSelect.value = urlSeason;
  }
  const initialPos = urlPos && POS_LABELS[urlPos] ? urlPos : "ST";

  if (
    els.btnRestoreView &&
    state.startupLastView &&
    isNonDefaultView(state.startupLastView) &&
    !shouldAutoRefresh &&
    !hasUrlViewParams
  ) {
    els.btnRestoreView.hidden = false;
  } else {
    state.startupLastView = null;
  }

  try {
    await loadMeta(state.season);
    const ok = await selectPosition(initialPos);
    const ds = activeDataset();
    if (ok && ds && urlRole && [...els.role.options].some((o) => o.value === urlRole) && els.role.value !== urlRole) {
      delete state.customDrafts[ds.position];
      state.scoreConfig = buildScoreConfigFromRole(
        ds,
        urlRole,
        urlRole.startsWith("custom:") ? null : state.scoreConfig?.method || "percentile"
      );
      refreshRoleSelectOptions(ds, state.scoreConfig.roleSlug);
      await refreshView();
    }
    syncUrlFromState(true);
  } finally {
    isBootstrapping = false;
  }

  if (shouldAutoRefresh) {
    refreshFromSave(serverStatus.saves?.[0]?.path || null, { background: true });
  }
}

init().catch((err) => {
  isBootstrapping = false;
  els.poolSummary.textContent = `Error loading scouting data: ${err.message}`;
  renderTableEmptyState("Could not load scouting data.", () => window.location.reload());
  showAppError(`Error loading scouting data: ${err.message}`, () => window.location.reload());
});
