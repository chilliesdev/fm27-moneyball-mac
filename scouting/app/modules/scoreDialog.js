import { METHOD_HINTS, POS_LABELS, getMetricDescription } from "./constants.js";
import { activeDataset, els, savePresets, state } from "./state.js";
import { matchesPlayer, readScalarFilters } from "./filters.js";
import {
  buildScoreConfigFromRole,
  computePoolRows,
  getMetricCatalog,
  getPosPresets,
  refreshRoleSelectOptions,
} from "./scoring.js";
import {
  clubNameOf,
  enableLightDismissFallback,
  escapeHtml,
  pctClass,
  playerName,
  showToast,
} from "./utils.js";

function syncWeightWarning(warningText = "") {
  if (!els.scoreTotalWeight?.parentElement) return;
  let warnEl = document.getElementById("score-weight-warning");
  if (!warningText) {
    if (warnEl) warnEl.hidden = true;
    return;
  }
  if (!warnEl) {
    warnEl = document.createElement("span");
    warnEl.id = "score-weight-warning";
    warnEl.className = "subtitle is-unavailable score-weight-warning";
    warnEl.setAttribute("role", "status");
    els.scoreTotalWeight.after(warnEl);
  }
  warnEl.textContent = warningText;
  warnEl.hidden = false;
}

function updateTotalWeightReadout(cfg) {
  const enabledItems = cfg.metrics.filter((m) => m.enabled);
  const totalWeight = enabledItems.reduce((s, m) => s + m.weight, 0);
  if (totalWeight <= 0) {
    els.scoreTotalWeight.textContent = `Enabled: ${enabledItems.length} · Total weight: 0.0 (Set ≥ 1 metric > 0)`;
    els.scoreTotalWeight.classList.add("is-unavailable");
  } else {
    els.scoreTotalWeight.textContent = `Enabled: ${enabledItems.length} · Total weight: ${totalWeight.toFixed(1)}`;
    els.scoreTotalWeight.classList.remove("is-unavailable");
  }
  if (els.scoreUnsavedBadge) {
    els.scoreUnsavedBadge.hidden = cfg.roleSlug !== "__custom_draft__";
  }
  return totalWeight;
}

export function isMetricUnavailableInDataset(dataset, key) {
  if (!dataset?.players?.length) return false;
  for (const p of dataset.players) {
    const raw = p[key];
    if (raw === null || raw === undefined || raw === "") continue;
    if (Number.isFinite(Number(raw))) return false;
  }
  return true;
}

function getEffectiveTotalWeight(dataset, cfg, availabilityCache) {
  let total = 0;
  for (const m of cfg?.metrics || []) {
    if (!m.enabled) continue;
    let unavailable = availabilityCache.get(m.key);
    if (unavailable === undefined) {
      unavailable = isMetricUnavailableInDataset(dataset, m.key);
      availabilityCache.set(m.key, unavailable);
    }
    if (!unavailable) total += m.weight;
  }
  return total;
}

function renderScoreMetricRows(dataset) {
  if (!dataset || !state.scoreConfig) return;
  const catalog = getMetricCatalog(dataset);
  const cfg = state.scoreConfig;
  updateTotalWeightReadout(cfg);
  const availabilityCache = new Map();
  const isUnavailable = (key) => {
    if (!availabilityCache.has(key)) {
      availabilityCache.set(key, isMetricUnavailableInDataset(dataset, key));
    }
    return availabilityCache.get(key);
  };
  const effectiveTotalWeight = getEffectiveTotalWeight(dataset, cfg, availabilityCache);
  syncWeightWarning("");

  const query = els.scoreMetricSearch.value.trim().toLowerCase();
  const catFilter = els.scoreCategoryFilter.value;
  const enabledOnly = els.scoreEnabledOnly.checked;

  const cfgByKey = new Map(cfg.metrics.map((m) => [m.key, m]));
  const orderedGroups = [];
  const seenKeys = new Set();

  const defaultGroupItems = [];
  for (const m of dataset.metrics || []) {
    const catMeta = catalog.byKey.get(m.key);
    if (!catMeta || seenKeys.has(m.key)) continue;
    seenKeys.add(m.key);
    defaultGroupItems.push(catMeta);
  }
  orderedGroups.push({ title: "Position Defaults", items: defaultGroupItems });

  const byCat = new Map();
  for (const catMeta of catalog.list) {
    if (seenKeys.has(catMeta.key)) continue;
    seenKeys.add(catMeta.key);
    if (!byCat.has(catMeta.category)) byCat.set(catMeta.category, []);
    byCat.get(catMeta.category).push(catMeta);
  }
  for (const [catName, items] of byCat.entries()) {
    orderedGroups.push({ title: catName, items });
  }

  const html = [];
  for (const grp of orderedGroups) {
    if (catFilter !== "all" && grp.title !== catFilter) continue;
    const visibleItems = grp.items.filter((catMeta) => {
      const cfgItem = cfgByKey.get(catMeta.key);
      if (!cfgItem) return false;
      if (enabledOnly && !cfgItem.enabled) return false;
      if (query && !catMeta.label.toLowerCase().includes(query) && !catMeta.key.toLowerCase().includes(query)) {
        return false;
      }
      return true;
    });
    if (!visibleItems.length) continue;

    html.push(`<div class="score-group-header">${escapeHtml(grp.title)}</div>`);
    for (const catMeta of visibleItems) {
      const cfgItem = cfgByKey.get(catMeta.key);
      const unavailable = isUnavailable(catMeta.key);
      const share =
        !unavailable && cfgItem.enabled && effectiveTotalWeight > 0
          ? ((cfgItem.weight / effectiveTotalWeight) * 100).toFixed(1)
          : "0.0";
      const isDefault = catalog.defaultKeys.has(catMeta.key);
      const dirLabel = `Scoring direction for ${catMeta.label}: ${cfgItem.higher_is_better ? "Higher is better" : "Lower is better"}`;
      const metricTip = getMetricDescription({ ...catMeta, higher_is_better: cfgItem.higher_is_better });
      const unavailableTag = unavailable
        ? `<span class="score-default-tag is-unavailable" title="Unavailable in current season">Unavailable</span>`
        : "";
      const shareHtml = unavailable
        ? `<span class="score-share-badge is-unavailable" title="No data — excluded from score">—</span>`
        : `<span class="score-share-badge">${share}%</span>`;
      html.push(`
        <div class="score-metric-row ${cfgItem.enabled ? "" : "is-disabled"}" data-key="${escapeHtml(catMeta.key)}">
          <label class="score-metric-label">
            <input type="checkbox" class="score-enable-cb" ${cfgItem.enabled ? "checked" : ""} aria-label="Enable ${escapeHtml(catMeta.label)}">
            <span class="score-metric-name" title="${escapeHtml(metricTip)}">
              <span>${escapeHtml(catMeta.label)}</span>
              ${isDefault ? `<span class="score-default-tag">Default</span>` : ""}
              ${unavailableTag}
            </span>
          </label>
          <button type="button" class="score-dir-btn" data-label="${escapeHtml(catMeta.label)}" aria-pressed="${Boolean(cfgItem.higher_is_better)}" aria-label="${escapeHtml(dirLabel)}" title="Toggle scoring direction (Higher vs Lower is better)">
            ${cfgItem.higher_is_better ? "Higher ↑" : "Lower ↓"}
          </button>
          <div class="score-weight-controls">
            <input type="range" class="score-weight-slider" min="0" max="5" step="0.1" value="${cfgItem.weight}" ${cfgItem.enabled ? "" : "disabled"} aria-label="${escapeHtml(catMeta.label)} weight slider">
            <input type="number" class="score-weight-num" min="0" max="5" step="0.1" value="${cfgItem.weight}" ${cfgItem.enabled ? "" : "disabled"} aria-label="${escapeHtml(catMeta.label)} weight value">
            ${shareHtml}
          </div>
        </div>
      `);
    }
  }

  const prevScroll = els.scoreMetricsList.scrollTop;
  els.scoreMetricsList.innerHTML = html.length
    ? html.join("")
    : `<div class="popover-empty">No metrics match your filter. <button type="button" class="btn-link" id="score-show-all-btn">Show all metrics</button></div>`;
  els.scoreMetricsList.scrollTop = prevScroll;
}

export function renderScoreDialog() {
  const dataset = activeDataset();
  if (!dataset || !state.scoreConfig) return;

  const catalog = getMetricCatalog(dataset);
  const cfg = state.scoreConfig;
  const method = cfg.method || "percentile";
  els.scoreMethod.value = method;
  els.scoreMethodHint.textContent = METHOD_HINTS[method] || "";
  els.scorePresetPos.textContent = dataset.position;
  els.scoreDialogSubtitle.textContent = `${POS_LABELS[dataset.position]} · ${catalog.list.length} metrics available`;
  if (els.scoreMetricSearch) {
    els.scoreMetricSearch.placeholder = `Search ${catalog.list.length} metrics...`;
  }

  const presets = getPosPresets(dataset.position);
  els.scorePresetSelect.innerHTML = [
    `<option value="">— Select saved preset —</option>`,
    ...presets.map((pr) => `<option value="${escapeHtml(pr.id)}">${escapeHtml(pr.name)}</option>`),
  ].join("");
  els.scorePresetSelect.value = cfg.presetId && presets.some((p) => p.id === cfg.presetId) ? cfg.presetId : "";
  const activePreset = presets.find((p) => p.id === els.scorePresetSelect.value);
  if (els.scoreUpdatePresetBtn) els.scoreUpdatePresetBtn.disabled = !activePreset;
  els.scoreRenamePresetBtn.disabled = !activePreset;
  els.scoreDeletePresetBtn.disabled = !activePreset;
  if (els.scorePresetName && document.activeElement !== els.scorePresetName) {
    els.scorePresetName.value = activePreset ? activePreset.name : "";
  }

  const prevCat = els.scoreCategoryFilter.value || "all";
  const categories = ["Position Defaults", ...new Set(catalog.list.map((m) => m.category).filter((c) => c !== "Position Defaults"))];
  els.scoreCategoryFilter.innerHTML = [
    `<option value="all">All Categories (${catalog.list.length})</option>`,
    ...categories.map((c) => `<option value="${escapeHtml(c)}">${escapeHtml(c)}</option>`),
  ].join("");
  if ([...els.scoreCategoryFilter.options].some((o) => o.value === prevCat)) {
    els.scoreCategoryFilter.value = prevCat;
  }

  renderScoreMetricRows(dataset);
  renderScorePreview(dataset);
}

export function renderScorePreview(dataset) {
  const scalar = readScalarFilters();
  const { rows } = computePoolRows(dataset, scalar, matchesPlayer);
  const pool = rows.length ? rows : computePoolRows(dataset, scalar, () => true).rows;
  const totalWeight = (state.scoreConfig?.metrics || [])
    .filter((m) => m.enabled)
    .reduce((s, m) => s + m.weight, 0);
  const sorted = [...pool]
    .sort((a, b) => {
      const sa = a.active_score != null && Number.isFinite(Number(a.active_score)) ? Number(a.active_score) : -Infinity;
      const sb = b.active_score != null && Number.isFinite(Number(b.active_score)) ? Number(b.active_score) : -Infinity;
      return sb - sa;
    })
    .slice(0, 5);
  els.scorePreviewNote.textContent =
    totalWeight <= 0
      ? "Set at least one enabled metric weight > 0 to calculate scores"
      : rows.length
        ? `Top 5 of ${rows.length.toLocaleString()} matching players`
        : `Filtered pool empty — Top 5 of ${pool.length.toLocaleString()} ${dataset.position} players`;

  els.scorePreviewList.innerHTML = sorted
    .map(
      (p, idx) => {
        const hasScore = p.active_score != null && Number.isFinite(Number(p.active_score));
        const sc = hasScore ? Number(p.active_score) : null;
        const pillHtml = hasScore
          ? `<span class="pct-pill ${pctClass(Math.round(sc))}">${sc.toFixed(1)}</span>`
          : `<span class="pct-pill pct-mid is-unavailable" title="Unavailable">—</span>`;
        return `
      <button type="button" class="score-preview-item" data-uid="${escapeHtml(p.uid)}" title="Inspect ${escapeHtml(playerName(p))}">
        <div class="score-preview-meta">
          <div class="score-preview-name">#${idx + 1} ${escapeHtml(playerName(p))}</div>
          <div class="score-preview-sub">${escapeHtml(clubNameOf(p))} · Age ${p.age ?? "?"} · ${p.minutes ?? "—"}m</div>
        </div>
        ${pillHtml}
      </button>
    `;
      }
    )
    .join("");
}

function updateScoreSharesInPlace(dataset, weightWarning = "") {
  const cfg = state.scoreConfig;
  updateTotalWeightReadout(cfg);
  const availabilityCache = new Map();
  const effectiveTotalWeight = getEffectiveTotalWeight(dataset, cfg, availabilityCache);
  const hasInvalidInput = Boolean(els.scoreMetricsList?.querySelector('.score-weight-num[aria-invalid="true"]'));
  syncWeightWarning(weightWarning || (hasInvalidInput ? "Weight must be between 0.0 and 5.0" : ""));
  const cfgByKey = new Map(cfg.metrics.map((m) => [m.key, m]));
  els.scoreMetricsList.querySelectorAll(".score-metric-row").forEach((row) => {
    const item = cfgByKey.get(row.dataset.key);
    const badge = row.querySelector(".score-share-badge");
    if (item && badge) {
      let unavailable = availabilityCache.get(item.key);
      if (unavailable === undefined) {
        unavailable = isMetricUnavailableInDataset(dataset, item.key);
        availabilityCache.set(item.key, unavailable);
      }
      if (unavailable) {
        badge.textContent = "—";
        badge.classList.add("is-unavailable");
        badge.title = "No data — excluded from score";
      } else {
        const share =
          item.enabled && effectiveTotalWeight > 0 ? ((item.weight / effectiveTotalWeight) * 100).toFixed(1) : "0.0";
        badge.textContent = `${share}%`;
        badge.classList.remove("is-unavailable");
        badge.removeAttribute("title");
      }
    }
  });
  renderScorePreview(dataset);
}

function markScoreCustomDraft() {
  const dataset = activeDataset();
  if (!dataset || !state.scoreConfig) return;
  state.scoreConfig.roleSlug = "__custom_draft__";
  state.customDrafts[dataset.position] = state.scoreConfig;
  refreshRoleSelectOptions(dataset, "__custom_draft__");
  const presets = getPosPresets(dataset.position);
  const hasActivePreset = Boolean(state.scoreConfig.presetId && presets.some((p) => p.id === state.scoreConfig.presetId));
  els.scorePresetSelect.value = hasActivePreset ? state.scoreConfig.presetId : "";
  if (els.scoreUnsavedBadge) {
    els.scoreUnsavedBadge.hidden = state.scoreConfig.roleSlug !== "__custom_draft__";
  }
  if (els.scoreUpdatePresetBtn) els.scoreUpdatePresetBtn.disabled = !hasActivePreset;
  els.scoreRenamePresetBtn.disabled = !hasActivePreset;
  els.scoreDeletePresetBtn.disabled = !hasActivePreset;
}

function flushScoreDialogChanges(onRefresh) {
  clearTimeout(state.scoreSyncTimer);
  if (state.scoreSyncRaf) cancelAnimationFrame(state.scoreSyncRaf);
  if (state.scoreDialogDirty) {
    state.scoreDialogDirty = false;
    onRefresh();
  }
}

function captureScoreDialogSnapshot() {
  state.scoreDialogSnapshot = state.scoreConfig
    ? {
        config: structuredClone(state.scoreConfig),
        hadDraft: Boolean(state.customDrafts[state.pos]),
        draft: state.customDrafts[state.pos] ? structuredClone(state.customDrafts[state.pos]) : null,
      }
    : null;
}

export function wireScoreDialogEvents(onRefresh, onOpenPlayer = null) {
  enableLightDismissFallback(els.scoreDialog);

  let isDiscarding = false;

  els.btnCustomizeScore.addEventListener("click", () => {
    isDiscarding = false;
    state.scoreDialogDirty = false;
    captureScoreDialogSnapshot();
    renderScoreDialog();
    els.scoreDialog.showModal();
  });

  const discardAndClose = () => {
    isDiscarding = true;
    const snap = state.scoreDialogSnapshot;
    const dataset = activeDataset();
    if (snap && dataset) {
      state.scoreConfig = snap.config;
      if (snap.hadDraft && snap.draft) state.customDrafts[dataset.position] = snap.draft;
      else delete state.customDrafts[dataset.position];
      refreshRoleSelectOptions(dataset, state.scoreConfig.roleSlug);
    }
    state.scoreDialogDirty = false;
    state.scoreDialogSnapshot = null;
    els.scoreDialog.close();
  };

  els.scoreCancelBtn?.addEventListener("click", discardAndClose);
  els.scoreDialog.addEventListener("cancel", (ev) => {
    ev.preventDefault();
    discardAndClose();
  });

  els.scoreCloseBtn.addEventListener("click", () => {
    const totalWeight = (state.scoreConfig?.metrics || [])
      .filter((m) => m.enabled)
      .reduce((s, m) => s + m.weight, 0);
    if (totalWeight <= 0) {
      showToast("Enable at least one metric with weight > 0 before applying");
      els.scoreMetricsList?.querySelector(".score-enable-cb")?.focus();
      return;
    }
    els.scoreDialog.close();
  });

  els.scoreDialog.addEventListener("close", () => {
    state.scoreDialogSnapshot = null;
    if (isDiscarding) {
      state.scoreDialogDirty = false;
      isDiscarding = false;
      return;
    }
    flushScoreDialogChanges(onRefresh);
  });

  els.scoreResetBtn.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const baseRole = state.scoreConfig?.roleSlug?.startsWith("custom:")
      ? state.scoreConfig.roleSlug
      : dataset.roles?.[state.scoreConfig?.roleSlug]
        ? state.scoreConfig.roleSlug
        : "overall";
    delete state.customDrafts[dataset.position];
    state.scoreConfig = buildScoreConfigFromRole(dataset, baseRole, "percentile");
    refreshRoleSelectOptions(dataset, state.scoreConfig.roleSlug);
    renderScoreDialog();
    state.scoreDialogDirty = true;
    showToast("Reset to role defaults (click Apply & Done to apply)");
  });

  els.scoreMethod.addEventListener("change", () => {
    if (!els.scoreDialog.open || isDiscarding || !state.scoreConfig) return;
    state.scoreConfig.method = els.scoreMethod.value;
    els.scoreMethodHint.textContent = METHOD_HINTS[state.scoreConfig.method] || "";
    const dataset = activeDataset();
    if (dataset) {
      markScoreCustomDraft();
      renderScorePreview(dataset);
    }
    state.scoreDialogDirty = true;
  });

  els.scoreMetricSearch.addEventListener("input", () => renderScoreMetricRows(activeDataset()));
  els.scoreCategoryFilter.addEventListener("change", () => renderScoreMetricRows(activeDataset()));
  els.scoreEnabledOnly.addEventListener("change", () => renderScoreMetricRows(activeDataset()));

  els.scoreDefaultsBtn?.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset || !state.scoreConfig) return;
    const catalog = getMetricCatalog(dataset);
    for (const item of state.scoreConfig.metrics) {
      const cat = catalog.byKey.get(item.key);
      item.enabled = catalog.defaultKeys.has(item.key);
      item.weight = 1;
      if (cat) item.higher_is_better = cat.higher_is_better;
    }
    markScoreCustomDraft();
    renderScoreDialog();
    state.scoreDialogDirty = true;
  });

  els.scoreEqualizeBtn?.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset || !state.scoreConfig) return;
    for (const item of state.scoreConfig.metrics) {
      if (item.enabled) item.weight = 1;
    }
    markScoreCustomDraft();
    renderScoreDialog();
    state.scoreDialogDirty = true;
  });

  els.scoreClearMetricsBtn?.addEventListener("click", () => {
    if (!state.scoreConfig) return;
    for (const item of state.scoreConfig.metrics) item.enabled = false;
    markScoreCustomDraft();
    renderScoreDialog();
    state.scoreDialogDirty = true;
  });

  els.scoreMetricsList.addEventListener("click", (ev) => {
    if (!els.scoreDialog.open || isDiscarding) return;
    if (ev.target.closest("#score-show-all-btn")) {
      if (els.scoreMetricSearch) els.scoreMetricSearch.value = "";
      if (els.scoreCategoryFilter) els.scoreCategoryFilter.value = "all";
      if (els.scoreEnabledOnly) els.scoreEnabledOnly.checked = false;
      renderScoreMetricRows(activeDataset());
      els.scoreMetricSearch?.focus();
      return;
    }
    const row = ev.target.closest(".score-metric-row");
    if (!row || !state.scoreConfig) return;
    const item = state.scoreConfig.metrics.find((m) => m.key === row.dataset.key);
    if (!item) return;

    const dirBtn = ev.target.closest(".score-dir-btn");
    if (dirBtn) {
      item.higher_is_better = !item.higher_is_better;
      const metricLabel = dirBtn.dataset.label || item.key;
      dirBtn.setAttribute(
        "aria-label",
        `Scoring direction for ${metricLabel}: ${item.higher_is_better ? "Higher is better" : "Lower is better"}`
      );
      dirBtn.setAttribute("aria-pressed", String(item.higher_is_better));
      dirBtn.textContent = item.higher_is_better ? "Higher ↑" : "Lower ↓";
      markScoreCustomDraft();
      const dataset = activeDataset();
      if (dataset) renderScorePreview(dataset);
      state.scoreDialogDirty = true;
    }
  });

  els.scoreMetricsList.addEventListener("change", (ev) => {
    if (!els.scoreDialog.open || isDiscarding) return;
    const row = ev.target.closest(".score-metric-row");
    if (!row || !state.scoreConfig) return;
    const item = state.scoreConfig.metrics.find((m) => m.key === row.dataset.key);
    const dataset = activeDataset();
    if (!item || !dataset) return;

    if (ev.target.classList.contains("score-enable-cb")) {
      item.enabled = ev.target.checked;
      row.classList.toggle("is-disabled", !item.enabled);
      const slider = row.querySelector(".score-weight-slider");
      const num = row.querySelector(".score-weight-num");
      if (slider) slider.disabled = !item.enabled;
      if (num) num.disabled = !item.enabled;
      markScoreCustomDraft();
      updateScoreSharesInPlace(dataset);
      state.scoreDialogDirty = true;
    } else if (ev.target.classList.contains("score-weight-num") || ev.target.classList.contains("score-weight-slider")) {
      const rawVal = Number(ev.target.value);
      const wasInvalid = ev.target.value.trim() === "" || !Number.isFinite(rawVal) || rawVal < 0 || rawVal > 5;
      const val = Math.max(0, Math.min(5, Number.isFinite(rawVal) ? rawVal : 0));
      item.weight = val;
      const slider = row.querySelector(".score-weight-slider");
      const num = row.querySelector(".score-weight-num");
      if (slider) slider.value = String(val);
      if (num) {
        num.value = String(val);
        num.removeAttribute("aria-invalid");
      }
      markScoreCustomDraft();
      updateScoreSharesInPlace(dataset);
      if (wasInvalid) showToast("Weights must be between 0.0 and 5.0");
      state.scoreDialogDirty = true;
    }
  });

  els.scoreMetricsList.addEventListener("input", (ev) => {
    if (!els.scoreDialog.open || isDiscarding) return;
    const isSlider = ev.target.classList.contains("score-weight-slider");
    const isNum = ev.target.classList.contains("score-weight-num");
    if (!isSlider && !isNum) return;
    const row = ev.target.closest(".score-metric-row");
    if (!row || !state.scoreConfig) return;
    const item = state.scoreConfig.metrics.find((m) => m.key === row.dataset.key);
    const dataset = activeDataset();
    if (!item || !dataset) return;

    const rawStr = ev.target.value;
    const trimmed = rawStr.trim();
    const rawNum = trimmed === "" ? NaN : Number(trimmed);
    const isValid = trimmed !== "" && Number.isFinite(rawNum) && rawNum >= 0 && rawNum <= 5;
    const val = Math.max(0, Math.min(5, Number.isFinite(rawNum) ? rawNum : 0));
    item.weight = val;
    if (isSlider) {
      const num = row.querySelector(".score-weight-num");
      if (num) {
        num.value = String(val);
        num.removeAttribute("aria-invalid");
      }
    } else {
      if (isValid) ev.target.removeAttribute("aria-invalid");
      else ev.target.setAttribute("aria-invalid", "true");
      const slider = row.querySelector(".score-weight-slider");
      if (slider) slider.value = String(val);
    }
    markScoreCustomDraft();
    updateScoreSharesInPlace(dataset, isValid ? "" : "Weight must be between 0.0 and 5.0");
    state.scoreDialogDirty = true;
  });

  els.scorePresetSelect.addEventListener("change", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const id = els.scorePresetSelect.value;
    if (!id) {
      if (state.scoreConfig) state.scoreConfig.presetId = null;
      if (els.scorePresetName && document.activeElement !== els.scorePresetName) {
        els.scorePresetName.value = "";
      }
      if (els.scoreUpdatePresetBtn) els.scoreUpdatePresetBtn.disabled = true;
      els.scoreRenamePresetBtn.disabled = true;
      els.scoreDeletePresetBtn.disabled = true;
      return;
    }
    state.scoreConfig = buildScoreConfigFromRole(dataset, `custom:${id}`);
    refreshRoleSelectOptions(dataset, `custom:${id}`);
    renderScoreDialog();
    state.scoreDialogDirty = true;
    flushScoreDialogChanges(onRefresh);
    captureScoreDialogSnapshot();
  });

  els.scoreSavePresetBtn.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset || !state.scoreConfig) return;
    const pos = dataset.position;
    const existing = getPosPresets(pos);
    const rawName = els.scorePresetName.value.trim() || `Custom ${pos} ${existing.length + 1}`;
    if (existing.some((p) => p.name.trim().toLowerCase() === rawName.toLowerCase())) {
      showToast(`Preset "${rawName}" already exists — choose a new name or click Update Selected`);
      els.scorePresetName?.focus();
      return;
    }
    const id = `p_${Date.now().toString(36)}_${Math.random().toString(36).slice(2, 6)}`;
    const enabledMetrics = state.scoreConfig.metrics
      .filter((m) => m.enabled)
      .map((m) => ({ key: m.key, weight: m.weight, higher_is_better: m.higher_is_better }));
    const totalPresetWeight = enabledMetrics.reduce((s, m) => s + m.weight, 0);
    if (!enabledMetrics.length || totalPresetWeight <= 0) {
      showToast("Enable at least one metric with weight > 0 to save a preset");
      return;
    }
    const newPreset = {
      id,
      name: rawName,
      method: state.scoreConfig.method || "percentile",
      metrics: enabledMetrics,
    };
    if (!state.presets[pos]) state.presets[pos] = [];
    state.presets[pos].push(newPreset);
    savePresets();
    delete state.customDrafts[pos];
    state.scoreConfig = buildScoreConfigFromRole(dataset, `custom:${id}`);
    refreshRoleSelectOptions(dataset, `custom:${id}`);
    renderScoreDialog();
    state.scoreDialogDirty = true;
    flushScoreDialogChanges(onRefresh);
    captureScoreDialogSnapshot();
    showToast(`Saved preset "${rawName}"`);
  });

  els.scoreUpdatePresetBtn?.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset || !state.scoreConfig) return;
    const id = els.scorePresetSelect.value;
    const existing = getPosPresets(dataset.position);
    const preset = existing.find((p) => p.id === id);
    if (!preset) return;
    const enabledMetrics = state.scoreConfig.metrics
      .filter((m) => m.enabled)
      .map((m) => ({ key: m.key, weight: m.weight, higher_is_better: m.higher_is_better }));
    const totalPresetWeight = enabledMetrics.reduce((s, m) => s + m.weight, 0);
    if (!enabledMetrics.length || totalPresetWeight <= 0) {
      showToast("Enable at least one metric with weight > 0 to update preset");
      return;
    }
    const nextName = els.scorePresetName.value.trim() || preset.name;
    if (existing.some((p) => p.id !== id && p.name.trim().toLowerCase() === nextName.toLowerCase())) {
      showToast(`Another preset named "${nextName}" already exists`);
      els.scorePresetName?.focus();
      return;
    }
    preset.name = nextName;
    preset.method = state.scoreConfig.method || "percentile";
    preset.metrics = enabledMetrics;
    savePresets();
    delete state.customDrafts[dataset.position];
    state.scoreConfig = buildScoreConfigFromRole(dataset, `custom:${id}`);
    refreshRoleSelectOptions(dataset, `custom:${id}`);
    renderScoreDialog();
    state.scoreDialogDirty = true;
    flushScoreDialogChanges(onRefresh);
    captureScoreDialogSnapshot();
    showToast(`Updated preset "${preset.name}"`);
  });

  els.scoreRenamePresetBtn.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const id = els.scorePresetSelect.value;
    const newName = els.scorePresetName.value.trim();
    if (!id || !newName) {
      showToast("Enter a preset name to rename");
      return;
    }
    const existing = getPosPresets(dataset.position);
    const preset = existing.find((p) => p.id === id);
    if (!preset) return;
    if (existing.some((p) => p.id !== id && p.name.trim().toLowerCase() === newName.toLowerCase())) {
      showToast(`Another preset named "${newName}" already exists`);
      els.scorePresetName?.focus();
      return;
    }
    preset.name = newName;
    savePresets();
    refreshRoleSelectOptions(dataset, `custom:${id}`);
    renderScoreDialog();
    showToast(`Renamed preset to "${newName}"`);
  });

  els.scorePreviewList?.addEventListener("click", (ev) => {
    const item = ev.target.closest(".score-preview-item[data-uid]");
    const dataset = activeDataset();
    if (!item || !dataset || !onOpenPlayer) return;
    const { rows } = computePoolRows(dataset, readScalarFilters(), matchesPlayer);
    const player =
      rows.find((p) => p.uid === item.dataset.uid) ||
      dataset.players.find((p) => p.uid === item.dataset.uid);
    if (player) onOpenPlayer(player, dataset);
  });

  els.scoreDeletePresetBtn.addEventListener("click", () => {
    const dataset = activeDataset();
    if (!dataset) return;
    const pos = dataset.position;
    const id = els.scorePresetSelect.value;
    if (!id) return;
    const list = getPosPresets(pos);
    const targetIdx = list.findIndex((p) => p.id === id);
    const target = targetIdx >= 0 ? list[targetIdx] : null;
    state.presets[pos] = list.filter((p) => p.id !== id);
    savePresets();
    els.scorePresetName.value = "";
    state.scoreConfig = buildScoreConfigFromRole(dataset, "overall", state.scoreConfig?.method);
    refreshRoleSelectOptions(dataset, "overall");
    renderScoreDialog();
    state.scoreDialogDirty = true;
    flushScoreDialogChanges(onRefresh);
    captureScoreDialogSnapshot();
    if (target) {
      showToast(`Deleted preset "${target.name}"`, {
        actionLabel: "Undo",
        onAction: () => {
          const cur = getPosPresets(pos);
          if (!cur.some((p) => p.id === target.id)) {
            const restored = [...cur];
            restored.splice(Math.min(targetIdx, restored.length), 0, target);
            state.presets[pos] = restored;
            savePresets();
          }
          const ds = activeDataset();
          if (ds && ds.position === pos) {
            state.scoreConfig = buildScoreConfigFromRole(ds, `custom:${target.id}`);
            refreshRoleSelectOptions(ds, `custom:${target.id}`);
            if (els.scoreDialog.open) {
              renderScoreDialog();
              captureScoreDialogSnapshot();
            }
            onRefresh();
          }
        },
      });
    }
  });
}
