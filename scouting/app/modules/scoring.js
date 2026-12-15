import { METHOD_LABELS } from "./constants.js";
import { els, state } from "./state.js";
import { escapeHtml } from "./utils.js";

export function getMetricCatalog(dataset) {
  if (state.catalogCache.has(dataset)) return state.catalogCache.get(dataset);

  const byKey = new Map();
  const list = [];
  for (const m of dataset.all_metrics || []) {
    const entry = {
      key: m.key,
      label: m.label,
      higher_is_better: Boolean(m.higher_is_better),
      category: m.category || "Other",
    };
    byKey.set(entry.key, entry);
    list.push(entry);
  }
  const defaultKeys = new Set();
  for (const m of dataset.metrics || []) {
    defaultKeys.add(m.key);
    if (!byKey.has(m.key)) {
      const entry = {
        key: m.key,
        label: m.label,
        higher_is_better: Boolean(m.higher_is_better),
        category: "Position Defaults",
      };
      byKey.set(entry.key, entry);
      list.push(entry);
    }
  }
  const catalog = { list, byKey, defaultKeys };
  state.catalogCache.set(dataset, catalog);
  return catalog;
}

export function bisectLeft(arr, target) {
  let lo = 0;
  let hi = arr.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (arr[mid] < target) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

export function bisectRight(arr, target) {
  let lo = 0;
  let hi = arr.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (arr[mid] <= target) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

export function datasetHasClubReputation(dataset) {
  if (!dataset?.players?.length) return true;
  if (state.repCoverageCache.has(dataset)) return state.repCoverageCache.get(dataset);
  let withRep = 0;
  const minNeeded = Math.min(10, dataset.players.length);
  for (const p of dataset.players) {
    if ((p.club_rep || 0) > 0) {
      withRep += 1;
      if (withRep >= minNeeded) break;
    }
  }
  const hasRep = withRep >= minNeeded;
  state.repCoverageCache.set(dataset, hasRep);
  return hasRep;
}

const SHRINK_PRIOR_MINUTES = 450;
const MIN_AGE_PEER_POOL = 10;

export function isShrinkablePer90(key) {
  return Boolean(key) && key.endsWith("_p90") && !key.startsWith("adj_") && key !== "club_gd_p90";
}

export function getBaselinePool(dataset, minMins, minRep, dynamicPct, options = null) {
  const agePeerPct = Boolean(options?.agePeerPct);
  const shrinkRates = Boolean(options?.shrinkRates);
  const effMinRep = datasetHasClubReputation(dataset) ? minRep : 0;
  const peerPool = dataset.players.filter(
    (p) => p.minutes >= minMins && (p.club_rep >= effMinRep || p.is_hull)
  );
  if (dynamicPct && peerPool.length >= 10) {
    return {
      pool: peerPool,
      peerCount: peerPool.length,
      isGlobal: false,
      tag: `${minMins}:${effMinRep}`,
      agePeerPct,
      shrinkRates,
    };
  }
  const minBase = dataset.baseline_minutes || 900;
  let globalPool = dataset.players.filter((p) => p.minutes >= minBase);
  if (globalPool.length < 20) globalPool = dataset.players;
  return {
    pool: globalPool,
    peerCount: peerPool.length,
    isGlobal: true,
    tag: `global:${minBase}`,
    agePeerPct,
    shrinkRates,
  };
}

function buildDistFromValues(rawVals) {
  const n = rawVals.length;
  if (n === 0) {
    return { n: 0, mean: 0, std: 0, min: 0, max: 0, sorted: new Float64Array(0) };
  }
  const sorted = Float64Array.from(rawVals);
  let sum = 0;
  let min = sorted[0];
  let max = sorted[0];
  for (let i = 0; i < n; i++) {
    const v = sorted[i];
    sum += v;
    if (v < min) min = v;
    if (v > max) max = v;
  }
  const mean = sum / n;
  let sq = 0;
  for (let i = 0; i < n; i++) {
    const d = sorted[i] - mean;
    sq += d * d;
  }
  const std = Math.sqrt(sq / n);
  sorted.sort();
  return { n, mean, std, min, max, sorted };
}

function getPoolMetricCache(dataset, cacheTag) {
  let pools = state.distCache.get(dataset);
  if (!pools) {
    pools = new Map();
    state.distCache.set(dataset, pools);
  }
  let metricMap = pools.get(cacheTag);
  if (!metricMap) {
    metricMap = new Map();
    pools.set(cacheTag, metricMap);
  }
  return metricMap;
}

export function getMetricDist(dataset, baseline, key) {
  const metricMap = getPoolMetricCache(dataset, baseline.tag);
  if (metricMap.has(key)) return metricMap.get(key);

  const pool = baseline.pool;
  const rawVals = [];
  for (let i = 0; i < pool.length; i++) {
    const raw = pool[i][key];
    if (raw === null || raw === undefined || raw === "") continue;
    const num = Number(raw);
    if (Number.isFinite(num)) rawVals.push(num);
  }
  const dist = buildDistFromValues(rawVals);
  metricMap.set(key, dist);
  return dist;
}

function shrinkValue(val, mins, priorMean) {
  if (val === null || val === undefined || val === "") return null;
  const x = Number(val);
  const m = Number(mins);
  if (!Number.isFinite(x) || !Number.isFinite(m) || m <= 0) return null;
  return (x * m + priorMean * SHRINK_PRIOR_MINUTES) / (m + SHRINK_PRIOR_MINUTES);
}

function getAgePeerSubpool(baseline, ageInt) {
  if (!baseline._agePools) baseline._agePools = new Map();
  const bucket = ageInt <= 21 ? 21 : ageInt;
  if (baseline._agePools.has(bucket)) return { bucket, pool: baseline._agePools.get(bucket) };
  const agePool = baseline.pool.filter((peer) => {
    const pa = Number(peer.age);
    if (!Number.isFinite(pa)) return false;
    const pInt = Math.round(pa);
    return ageInt <= 21 ? pInt <= 21 : Math.abs(pInt - ageInt) <= 1;
  });
  const resolved = agePool.length >= MIN_AGE_PEER_POOL ? agePool : null;
  baseline._agePools.set(bucket, resolved);
  return { bucket, pool: resolved };
}

function getEffectiveMetricInput(dataset, baseline, player, key, rawDist) {
  if (!baseline || (!baseline.shrinkRates && !baseline.agePeerPct)) {
    return { val: player?.[key], dist: rawDist };
  }
  const applyShrink = Boolean(baseline.shrinkRates && isShrinkablePer90(key) && rawDist && rawDist.n > 0);
  const shrinkMean = applyShrink ? rawDist.mean : null;
  const effVal = applyShrink ? shrinkValue(player?.[key], player?.minutes, shrinkMean) : player?.[key];

  let targetPool = baseline.pool;
  let subTag = baseline.tag;
  if (baseline.agePeerPct && player?.age !== null && player?.age !== undefined && player?.age !== "") {
    const ageNum = Number(player.age);
    if (Number.isFinite(ageNum)) {
      const { bucket, pool: agePool } = getAgePeerSubpool(baseline, Math.round(ageNum));
      if (agePool) {
        targetPool = agePool;
        subTag = `${subTag}:age${bucket}`;
      }
    }
  }
  if (applyShrink) {
    subTag = `${subTag}:shrink`;
  }
  if (subTag === baseline.tag) {
    return { val: effVal, dist: rawDist };
  }

  const metricMap = getPoolMetricCache(dataset, subTag);
  let dist = metricMap.get(key);
  if (!dist) {
    const vals = [];
    for (let i = 0; i < targetPool.length; i++) {
      const item = targetPool[i];
      const v = applyShrink ? shrinkValue(item[key], item.minutes, shrinkMean) : item[key];
      if (v === null || v === undefined || v === "") continue;
      const num = Number(v);
      if (Number.isFinite(num)) vals.push(num);
    }
    dist = buildDistFromValues(vals);
    metricMap.set(key, dist);
  }
  return { val: effVal, dist };
}

export function scoreMetric(val, method, higher, dist, fallbackPct, defaultHigher) {
  if (val === null || val === undefined || val === "") return null;
  const x = Number(val);
  if (!Number.isFinite(x)) return null;
  if (!dist || dist.n === 0) {
    if (method === "percentile" && fallbackPct !== null && fallbackPct !== undefined) {
      return higher === defaultHigher ? fallbackPct : 100 - fallbackPct;
    }
    return null;
  }
  if (method === "zscore") {
    if (dist.std === 0 || !Number.isFinite(dist.std)) return 50;
    let z = (x - dist.mean) / dist.std;
    if (!higher) z = -z;
    return Math.max(0, Math.min(100, 50 + z * (50 / 3)));
  }
  if (method === "minmax") {
    if (dist.max === dist.min) return 50;
    let norm = ((x - dist.min) / (dist.max - dist.min)) * 100;
    if (!higher) norm = 100 - norm;
    return Math.max(0, Math.min(100, norm));
  }
  if (dist.min === dist.max) return 50;
  const mid = (bisectLeft(dist.sorted, x) + bisectRight(dist.sorted, x)) / 2;
  let pct = (mid / dist.n) * 100;
  if (!higher) pct = 100 - pct;
  return Math.max(0, Math.min(100, Math.round(pct)));
}

export function getActiveScoreConfig(dataset) {
  if (!dataset) return null;
  if (dataset.position === state.pos && state.scoreConfig) return state.scoreConfig;
  if (state.customDrafts?.[dataset.position]) return state.customDrafts[dataset.position];
  return buildScoreConfigFromRole(dataset, "overall", "percentile");
}

export function getActiveScoreMeta(dataset) {
  const cfg = getActiveScoreConfig(dataset);
  if (!cfg) return null;
  const method = cfg.method || "percentile";
  const methodLabel = METHOD_LABELS[method] || "Percentile";
  let label = "Overall Moneyball Score";
  if (cfg.roleSlug === "__custom_draft__") {
    const basePreset = cfg.presetId ? getPosPresets(dataset.position).find((p) => p.id === cfg.presetId) : null;
    label = basePreset ? `${basePreset.name} (Draft)` : "Custom (Unsaved)";
  } else if (cfg.roleSlug?.startsWith("custom:")) {
    const presetId = cfg.roleSlug.slice(7);
    label = getPosPresets(dataset.position).find((p) => p.id === presetId)?.name || "Custom Preset";
  } else if (cfg.roleSlug && cfg.roleSlug !== "overall") {
    label = dataset.roles?.[cfg.roleSlug]?.label || cfg.roleSlug;
  }
  return { roleSlug: cfg.roleSlug, label, method, methodLabel };
}

export function getDatasetLeagueTiers(dataset) {
  if (!dataset?.players?.length) return [];
  if (state.leagueRepIndex.has(dataset)) return state.leagueRepIndex.get(dataset);
  const byLeague = new Map();
  for (const p of dataset.players) {
    const lg = p.league;
    const rep = p.league_avg_rep !== null && p.league_avg_rep !== undefined ? Number(p.league_avg_rep) : NaN;
    if (!lg || !Number.isFinite(rep) || rep <= 0) continue;
    if (!byLeague.has(lg)) byLeague.set(lg, rep);
  }
  const list = [...byLeague.entries()]
    .map(([league, rep]) => ({ league, rep }))
    .sort((a, b) => b.rep - a.rep || a.league.localeCompare(b.league));
  state.leagueRepIndex.set(dataset, list);
  return list;
}

export function getActiveLeagueTarget(meta = state.meta) {
  const trans = meta?.league_translation;
  const scoreSlopeRaw = Number(trans?.score_slope);
  const outputSlopeRaw = Number(trans?.output_log_slope);
  const ratingSlopeRaw = Number(trans?.rating_slope);
  const scoreSlope = Number.isFinite(scoreSlopeRaw) ? scoreSlopeRaw : -4.5;
  const outputLogSlope = Number.isFinite(outputSlopeRaw) ? outputSlopeRaw : -0.14;
  const ratingSlope = Number.isFinite(ratingSlopeRaw) ? ratingSlopeRaw : -0.14;
  const sampleTransfers = Number(trans?.sample_transfers || 0);

  if (state.targetLeagueOverride && Number.isFinite(Number(state.targetLeagueOverride.rep)) && Number(state.targetLeagueOverride.rep) > 0) {
    return {
      league: String(state.targetLeagueOverride.league || ""),
      rep: Number(state.targetLeagueOverride.rep),
      isOverride: true,
      scoreSlope,
      outputLogSlope,
      ratingSlope,
      sampleTransfers,
    };
  }
  const targetRepRaw = trans?.target_rep ?? meta?.club_league_avg_rep ?? meta?.club_reputation;
  const targetRep = targetRepRaw !== null && targetRepRaw !== undefined ? Number(targetRepRaw) : NaN;
  const targetLeague = String(trans?.target_league || meta?.club_league || meta?.club_short_name || "");
  return {
    league: targetLeague,
    rep: Number.isFinite(targetRep) && targetRep > 0 ? targetRep : null,
    isOverride: false,
    scoreSlope,
    outputLogSlope,
    ratingSlope,
    sampleTransfers,
  };
}

export function computeProjectedLeagueScore(player, baseScore, meta = state.meta) {
  const target = getActiveLeagueTarget(meta);
  const empty = {
    projScore: null,
    projDelta: null,
    projGx: null,
    projRating: null,
    effRep: null,
    targetRep: target.rep,
    targetLeague: target.league,
    isOverride: target.isOverride,
    stepUpK: null,
    diffRep: null,
    isSameLeague: false,
    verdict: null,
    scoreSlope: target.scoreSlope,
    outputLogSlope: target.outputLogSlope,
    ratingSlope: target.ratingSlope,
    sampleTransfers: target.sampleTransfers,
  };
  if (target.rep == null || target.rep <= 0) return empty;

  const lgRep = player?.league_avg_rep !== null && player?.league_avg_rep !== undefined ? Number(player.league_avg_rep) : NaN;
  const clubRep = player?.club_rep !== null && player?.club_rep !== undefined ? Number(player.club_rep) : NaN;
  const effRep = Number.isFinite(lgRep) && lgRep > 0 ? lgRep : Number.isFinite(clubRep) && clubRep > 0 ? clubRep : NaN;
  if (!Number.isFinite(effRep) || effRep <= 0) return empty;

  const isSameLeague = Boolean(target.league && player?.league === target.league);
  const diffRep = isSameLeague ? 0 : Math.round(target.rep - effRep);
  const rawStepK = isSameLeague ? 0 : (target.rep - effRep) / 1000;
  const stepUpK = Math.max(-4, Math.min(4, rawStepK));

  let projScore = null;
  let projDelta = null;
  if (baseScore !== null && baseScore !== undefined && baseScore !== "" && Number.isFinite(Number(baseScore))) {
    const baseNum = Number(baseScore);
    projScore = Math.round(Math.max(0, Math.min(100, baseNum + target.scoreSlope * stepUpK)) * 10) / 10;
    projDelta = Math.round((projScore - baseNum) * 10) / 10;
  }

  let projGx = null;
  if (player?.npxg_xa_p90 !== null && player?.npxg_xa_p90 !== undefined && player?.npxg_xa_p90 !== "" && Number.isFinite(Number(player.npxg_xa_p90))) {
    const gxNum = Number(player.npxg_xa_p90);
    projGx = Math.round(Math.max(0, gxNum * Math.exp(target.outputLogSlope * stepUpK)) * 1000) / 1000;
  }

  let projRating = null;
  if (player?.avg_rating !== null && player?.avg_rating !== undefined && player?.avg_rating !== "" && Number.isFinite(Number(player.avg_rating))) {
    const ratNum = Number(player.avg_rating);
    projRating = Math.round(Math.max(1, Math.min(10, ratNum + target.ratingSlope * stepUpK)) * 100) / 100;
  }

  let verdict;
  if (isSameLeague) verdict = { label: "Same League", tone: "neutral" };
  else if (diffRep <= -250) verdict = { label: "Step Down", tone: "pos" };
  else if (diffRep < 250) verdict = { label: "Similar Tier", tone: "neutral" };
  else if (diffRep < 1200) verdict = { label: "Small Step Up", tone: "good" };
  else if (diffRep < 2200) verdict = { label: "Moderate Step Up", tone: "warn" };
  else verdict = { label: "Big Step Risk", tone: "risk" };

  return {
    projScore,
    projDelta,
    projGx,
    projRating,
    effRep,
    targetRep: target.rep,
    targetLeague: target.league,
    isOverride: target.isOverride,
    stepUpK,
    diffRep,
    isSameLeague,
    verdict,
    scoreSlope: target.scoreSlope,
    outputLogSlope: target.outputLogSlope,
    ratingSlope: target.ratingSlope,
    sampleTransfers: target.sampleTransfers,
  };
}

export function resolvePlayerActiveScore(player, dataset, baseline) {
  if (!player || !dataset) {
    return { score: null, hasScoreContext: false, meta: null };
  }
  const meta = getActiveScoreMeta(dataset);
  if (Object.prototype.hasOwnProperty.call(player, "active_score")) {
    return { score: player.active_score, hasScoreContext: true, meta };
  }
  const cfg = getActiveScoreConfig(dataset);
  const catalog = getMetricCatalog(dataset);
  const method = cfg?.method || "percentile";
  const enabledItems = (cfg?.metrics || []).filter((m) => m.enabled);
  let totalWeight = 0;
  for (const item of enabledItems) totalWeight += item.weight;
  if (totalWeight <= 0) {
    return { score: null, hasScoreContext: true, meta };
  }
  let weightedSum = 0;
  let usedWeight = 0;
  for (const item of enabledItems) {
    const catMeta = catalog.byKey.get(item.key);
    const defaultHigher = catMeta?.higher_is_better ?? true;
    const rawDist = getMetricDist(dataset, baseline, item.key);
    const { val, dist } = getEffectiveMetricInput(dataset, baseline, player, item.key, rawDist);
    const rawVal = scoreMetric(val, method, item.higher_is_better, dist, player[`pct_${item.key}`], defaultHigher);
    if (rawVal === undefined || rawVal === null) continue;
    weightedSum += rawVal * item.weight;
    usedWeight += item.weight;
  }
  const score = usedWeight > 0 ? Math.round((weightedSum / usedWeight) * 10) / 10 : null;
  return { score, hasScoreContext: true, meta };
}

export function getPlayerMetricPct(player, key, dataset, baseline) {
  if (player?.active_pcts && Object.prototype.hasOwnProperty.call(player.active_pcts, key)) {
    return player.active_pcts[key];
  }
  const catalog = getMetricCatalog(dataset);
  const meta = catalog.byKey.get(key);
  const config = getActiveScoreConfig(dataset);
  const cfgItem = config?.metrics.find((m) => m.key === key);
  const higher = cfgItem ? cfgItem.higher_is_better : (meta?.higher_is_better ?? true);
  const method = config?.method || "percentile";
  const rawDist = getMetricDist(dataset, baseline, key);
  const { val, dist } = getEffectiveMetricInput(dataset, baseline, player, key, rawDist);
  const raw = scoreMetric(val, method, higher, dist, player?.[`pct_${key}`], meta?.higher_is_better ?? true);
  return raw === null ? null : Math.round(raw);
}

export function getPosPresets(pos) {
  const list = state.presets?.[pos];
  return Array.isArray(list) ? list : [];
}

export function buildScoreConfigFromRole(dataset, roleValue, preserveMethod = null) {
  const catalog = getMetricCatalog(dataset);
  const pos = dataset.position;

  if (roleValue && roleValue.startsWith("custom:")) {
    const presetId = roleValue.slice(7);
    const preset = getPosPresets(pos).find((p) => p.id === presetId);
    if (preset) {
      const presetMap = new Map(preset.metrics.map((m) => [m.key, m]));
      return {
        pos,
        roleSlug: roleValue,
        presetId,
        method: preset.method || "percentile",
        metrics: catalog.list.map((cat) => {
          const saved = presetMap.get(cat.key);
          return {
            key: cat.key,
            weight: saved ? Math.max(0, Math.min(5, Number(saved.weight) || 0)) : 1,
            higher_is_better: saved ? Boolean(saved.higher_is_better) : cat.higher_is_better,
            enabled: Boolean(saved),
          };
        }),
      };
    }
  }

  const slug = roleValue && (roleValue === "overall" || dataset.roles[roleValue]) ? roleValue : "overall";
  const roleKeys =
    slug === "overall"
      ? new Set(dataset.metrics.map((m) => m.key))
      : new Set(dataset.roles[slug]?.metrics || dataset.metrics.map((m) => m.key));

  return {
    pos,
    roleSlug: slug,
    presetId: null,
    method: preserveMethod || state.scoreConfig?.method || "percentile",
    metrics: catalog.list.map((cat) => ({
      key: cat.key,
      weight: 1,
      higher_is_better: cat.higher_is_better,
      enabled: roleKeys.has(cat.key),
    })),
  };
}

export function refreshRoleSelectOptions(dataset, desiredValue) {
  const pos = dataset.position;
  const roleEntries = Object.entries(dataset.roles || {});
  const presets = getPosPresets(pos);
  const parts = [
    `<option value="overall">Overall Moneyball Score</option>`,
    ...roleEntries.map(([slug, info]) => `<option value="${escapeHtml(slug)}">${escapeHtml(info.label)}</option>`),
  ];
  if (presets.length) {
    parts.push(
      `<optgroup label="Custom Presets">${presets
        .map((p) => `<option value="custom:${escapeHtml(p.id)}">${escapeHtml(p.name)}</option>`)
        .join("")}</optgroup>`
    );
  }
  if (desiredValue === "__custom_draft__") {
    parts.push(`<option value="__custom_draft__">Custom (Unsaved)</option>`);
  }
  els.role.innerHTML = parts.join("");
  if (desiredValue && [...els.role.options].some((o) => o.value === desiredValue)) {
    els.role.value = desiredValue;
  } else {
    els.role.value = "overall";
  }
}

export function computePoolRows(dataset, scalar, matchesFn) {
  const baseline = getBaselinePool(dataset, scalar.minMins, scalar.minRep, scalar.dynamicPct, {
    agePeerPct: scalar.agePeerPct,
    shrinkRates: scalar.shrinkRates,
  });
  const catalog = getMetricCatalog(dataset);

  const cfg = state.scoreConfig || buildScoreConfigFromRole(dataset, "overall");
  const method = cfg.method || "percentile";
  const enabledItems = cfg.metrics.filter((m) => m.enabled);
  const cfgByKey = new Map(cfg.metrics.map((m) => [m.key, m]));

  const pctKeys = new Set(dataset.metrics.map((m) => m.key));
  for (const item of enabledItems) pctKeys.add(item.key);
  const colPrefs = state.colPrefs?.[dataset.position];
  if (colPrefs) {
    for (const [k, vis] of Object.entries(colPrefs)) {
      if (vis && catalog.byKey.has(k)) pctKeys.add(k);
    }
  }

  const dists = new Map();
  for (const k of pctKeys) {
    dists.set(k, getMetricDist(dataset, baseline, k));
  }

  let totalWeight = 0;
  for (const item of enabledItems) totalWeight += item.weight;

  const out = [];
  for (const p of dataset.players) {
    if (!matchesFn(p, scalar)) continue;

    const activePcts = {};
    const rawScores = new Map();
    for (const k of pctKeys) {
      const catMeta = catalog.byKey.get(k);
      const defaultHigher = catMeta?.higher_is_better ?? true;
      const higher = cfgByKey.get(k)?.higher_is_better ?? defaultHigher;
      const { val, dist } = getEffectiveMetricInput(dataset, baseline, p, k, dists.get(k));
      const raw = scoreMetric(val, method, higher, dist, p[`pct_${k}`], defaultHigher);
      if (raw !== null) {
        rawScores.set(k, raw);
        activePcts[k] = Math.round(raw);
      } else {
        activePcts[k] = null;
      }
    }

    let activeScore = null;
    if (totalWeight > 0) {
      let weightedSum = 0;
      let usedWeight = 0;
      for (const item of enabledItems) {
        const rawVal = rawScores.get(item.key);
        if (rawVal === undefined || rawVal === null) continue;
        weightedSum += rawVal * item.weight;
        usedWeight += item.weight;
      }
      if (usedWeight > 0) {
        activeScore = Math.round((weightedSum / usedWeight) * 10) / 10;
      }
    }

    const proj = computeProjectedLeagueScore(p, activeScore, state.meta);

    out.push({
      ...p,
      active_pcts: activePcts,
      active_score: activeScore,
      proj_active_score: proj.projScore,
      proj_active_delta: proj.projDelta,
      proj_active_target: proj.targetLeague,
    });
  }

  return { rows: out, baseline };
}
