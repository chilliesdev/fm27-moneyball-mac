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
const NULL_CACHE_KEY = Object.freeze({});
const poolTranslationStatsCache = new WeakMap();

const POSITION_FAMILIES = {
  GK: "GK",
  CB: "DEF",
  FB_WB: "DEF",
  DM: "MID",
  CM: "MID",
  AM: "ATT",
  W: "ATT",
  ST: "ATT",
};

const TOKEN_TO_POS_GROUP = {
  GK: "GK",
  DC: "CB",
  DL: "FB_WB",
  DR: "FB_WB",
  WBL: "FB_WB",
  WBR: "FB_WB",
  DM: "DM",
  MC: "CM",
  ML: "W",
  MR: "W",
  AMC: "AM",
  AML: "W",
  AMR: "W",
  STC: "ST",
  ST: "ST",
};

const DEFAULT_SCORE_MODEL = {
  b0: 0.04,
  b_s: 0.48,
  dk_by_fam: { ATT: -0.24, MID: -0.03, DEF: 0.03, GK: -0.24 },
  b_c1: -0.18,
  b_c2: 0.37,
  mins_prior: 450.0,
};

const DEFAULT_RATING_MODEL = {
  b0: 0.0,
  b_s: 0.35,
  b_dk: -0.025,
  b_c1: 0.0,
  b_c2: 0.044,
  mins_prior: 450.0,
  pos_means: {},
  lg_pos_means: {},
};

const DEFAULT_GX_MODEL = {
  eps: 0.03,
  b0: 0.0,
  b_s: 0.51,
  b_dk: -0.089,
  b_c1: -0.04,
  b_c2: 0.066,
  mins_prior: 450.0,
  pos_means: {},
  lg_pos_means: {},
};

function finiteNum(val) {
  if (val === null || val === undefined || val === "") return null;
  const num = Number(val);
  return Number.isFinite(num) ? num : null;
}

function clamp(val, lo, hi) {
  return Math.max(lo, Math.min(hi, val));
}

function roundTo(val, decimals) {
  const factor = 10 ** decimals;
  return Math.round(val * factor) / factor;
}

function computeMedian(vals) {
  if (!vals.length) return null;
  const sorted = [...vals].sort((a, b) => a - b);
  const mid = sorted.length >> 1;
  return sorted.length % 2 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
}

function computeMeanAndVariance(vals) {
  const n = vals.length;
  if (n === 0) return null;
  let sum = 0;
  for (let i = 0; i < n; i++) sum += vals[i];
  const mean = sum / n;
  let sq = 0;
  for (let i = 0; i < n; i++) {
    const d = vals[i] - mean;
    sq += d * d;
  }
  return { mean, variance: sq / n };
}

function resolvePlayerPosGroup(player, posGroup = null) {
  if (posGroup && POSITION_FAMILIES[posGroup]) return posGroup;
  if (player?.pos_group && POSITION_FAMILIES[player.pos_group]) return player.pos_group;
  const raw = String(player?.positions || "");
  for (const part of raw.split(";")) {
    const tok = part.trim();
    if (TOKEN_TO_POS_GROUP[tok]) return TOKEN_TO_POS_GROUP[tok];
  }
  return null;
}

function mergeTranslationSubmodel(raw, defaults) {
  const src = raw && typeof raw === "object" ? raw : {};
  const merged = { ...defaults, ...src };
  if (defaults.dk_by_fam) {
    merged.dk_by_fam = { ...defaults.dk_by_fam, ...(src.dk_by_fam || {}) };
  }
  if (defaults.pos_means) {
    merged.pos_means = src.pos_means && typeof src.pos_means === "object" ? src.pos_means : {};
  }
  if (defaults.lg_pos_means) {
    merged.lg_pos_means = src.lg_pos_means && typeof src.lg_pos_means === "object" ? src.lg_pos_means : {};
  }
  return merged;
}

function computeWeightedScoreFromItems(enabledItems, getItemScoreFn) {
  let totalWeight = 0;
  for (const item of enabledItems) totalWeight += item.weight;
  if (totalWeight <= 0) return null;
  let weightedSum = 0;
  let usedWeight = 0;
  for (const item of enabledItems) {
    const rawVal = getItemScoreFn(item);
    if (rawVal === undefined || rawVal === null) continue;
    weightedSum += rawVal * item.weight;
    usedWeight += item.weight;
  }
  return usedWeight > 0 ? roundTo(weightedSum / usedWeight, 1) : null;
}

function scorePlayerEnabledItems(player, dataset, baseline, method, enabledItems, catalog, dists = null) {
  return computeWeightedScoreFromItems(enabledItems, (item) => {
    const catMeta = catalog.byKey.get(item.key);
    const defaultHigher = catMeta?.higher_is_better ?? true;
    const rawDist = dists ? dists.get(item.key) : getMetricDist(dataset, baseline, item.key);
    const { val, dist } = getEffectiveMetricInput(dataset, baseline, player, item.key, rawDist);
    return scoreMetric(val, method, item.higher_is_better, dist, player[`pct_${item.key}`], defaultHigher);
  });
}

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
  const loadedGlobal = globalPool.filter((p) => p.league_tier === "loaded");
  const useLoadedGlobal = loadedGlobal.length >= 20;
  return {
    pool: useLoadedGlobal ? loadedGlobal : globalPool,
    peerCount: peerPool.length,
    isGlobal: true,
    tag: useLoadedGlobal ? `global:${minBase}:loaded` : `global:${minBase}`,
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

export function getDatasetLeagueTiers(dataset, meta = state.meta) {
  const dsKey = dataset && typeof dataset === "object" ? dataset : NULL_CACHE_KEY;
  const metaKey = meta && typeof meta === "object" ? meta : NULL_CACHE_KEY;
  let metaMap = state.leagueRepIndex.get(dsKey);
  if (metaMap && !(metaMap instanceof WeakMap)) {
    metaMap = new WeakMap();
    state.leagueRepIndex.set(dsKey, metaMap);
  }
  if (metaMap?.has(metaKey)) return metaMap.get(metaKey);

  const loadedLeagues = meta?.loaded_leagues;
  let list = [];
  if (loadedLeagues && typeof loadedLeagues === "object" && Object.keys(loadedLeagues).length > 0) {
    for (const [league, info] of Object.entries(loadedLeagues)) {
      const rep = finiteNum(info?.rep);
      if (!league || rep == null || rep <= 0) continue;
      list.push({
        league,
        rep,
        clubCount: info?.club_count ?? null,
        tierSource: info?.tier_source ?? null,
        avgPpg: info?.avg_ppg ?? null,
      });
    }
    list.sort((a, b) => b.rep - a.rep || a.league.localeCompare(b.league));
  } else if (dataset?.players?.length) {
    const byLeague = new Map();
    for (const p of dataset.players) {
      if (p.league_tier !== undefined && p.league_tier !== "loaded") continue;
      const lg = p.league;
      const rep = finiteNum(p.league_avg_rep);
      if (!lg || rep == null || rep <= 0) continue;
      if (!byLeague.has(lg)) byLeague.set(lg, rep);
    }
    list = [...byLeague.entries()]
      .map(([league, rep]) => ({ league, rep, clubCount: null, tierSource: null, avgPpg: null }))
      .sort((a, b) => b.rep - a.rep || a.league.localeCompare(b.league));
  }

  if (!metaMap) {
    metaMap = new WeakMap();
    state.leagueRepIndex.set(dsKey, metaMap);
  }
  metaMap.set(metaKey, list);
  return list;
}

export function getActiveLeagueTarget(meta = state.meta) {
  const trans = meta?.league_translation;
  const scoreModel = mergeTranslationSubmodel(trans?.score_model, DEFAULT_SCORE_MODEL);
  const ratingModel = mergeTranslationSubmodel(trans?.rating_model, DEFAULT_RATING_MODEL);
  const gxModel = mergeTranslationSubmodel(trans?.gx_model, DEFAULT_GX_MODEL);
  const modelVersion = Number(trans?.model_version || (trans?.score_model ? 2 : 1));
  const sampleTransfers = Number(trans?.sample_transfers || 0);
  const ratingTransfers = Number(trans?.rating_transfers || 0);
  const outputTransfers = Number(trans?.output_transfers || 0);

  let league = "";
  let rep = null;
  let isOverride = false;
  const overrideRep = finiteNum(state.targetLeagueOverride?.rep);
  if (state.targetLeagueOverride && overrideRep != null && overrideRep > 0) {
    league = String(state.targetLeagueOverride.league || "");
    const loadedRep = finiteNum(meta?.loaded_leagues?.[league]?.rep);
    rep = loadedRep != null && loadedRep > 0 ? loadedRep : overrideRep;
    isOverride = true;
  } else {
    league = String(trans?.target_league || meta?.club_league || meta?.club_short_name || "");
    const repRaw =
      trans?.target_rep ??
      meta?.loaded_leagues?.[league]?.rep ??
      meta?.club_league_avg_rep ??
      meta?.club_reputation;
    const repNum = finiteNum(repRaw);
    rep = repNum != null && repNum > 0 ? repNum : null;
  }

  const managedClubRep = finiteNum(meta?.club_reputation);
  const targetClubRep =
    rep != null && league && meta?.club_league && league === meta.club_league && managedClubRep != null && managedClubRep > 0
      ? managedClubRep
      : rep;

  let loadedMedianRep = finiteNum(meta?.loaded_median_rep);
  if (loadedMedianRep == null || loadedMedianRep <= 0) {
    const loadedReps = Object.values(meta?.loaded_leagues || {})
      .map((info) => finiteNum(info?.rep))
      .filter((r) => r != null && r > 0);
    loadedMedianRep = computeMedian(loadedReps);
  }

  return {
    league,
    rep,
    targetClubRep,
    loadedMedianRep,
    isOverride,
    modelVersion,
    sampleTransfers,
    ratingTransfers,
    outputTransfers,
    scoreModel,
    ratingModel,
    gxModel,
  };
}

/**
 * Compute and cache dataset-level (mu, sd) stats per league and for (Other) on the active score scale.
 * Cached strictly by (dataset, baseline/score config) so table filtering never alters translation parameters.
 */
export function getActivePoolTranslationStats(dataset, baseline, cfg = null) {
  const defaultStats = { mu: 50, sd: 15 };
  if (!dataset?.players?.length || !baseline) {
    return { poolDefault: defaultStats, byLeague: new Map(), otherStats: defaultStats };
  }
  const resolvedCfg = cfg || getActiveScoreConfig(dataset);
  const method = resolvedCfg?.method || "percentile";
  const enabledItems = (resolvedCfg?.metrics || []).filter((m) => m.enabled);
  const enabledSig = enabledItems
    .map((m) => `${m.key}:${Number(m.weight) || 0}:${m.higher_is_better ? 1 : 0}`)
    .join(",");
  const configSig = `${baseline.tag}|age:${baseline.agePeerPct ? 1 : 0}|shrink:${baseline.shrinkRates ? 1 : 0}|m:${method}|${enabledSig}`;

  let bySig = poolTranslationStatsCache.get(dataset);
  if (!bySig) {
    bySig = new Map();
    poolTranslationStatsCache.set(dataset, bySig);
  }
  if (bySig.has(configSig)) return bySig.get(configSig);

  const catalog = getMetricCatalog(dataset);
  const dists = new Map();
  for (const item of enabledItems) {
    dists.set(item.key, getMetricDist(dataset, baseline, item.key));
  }

  const scoredRows = [];
  for (const p of dataset.players) {
    const score = scorePlayerEnabledItems(p, dataset, baseline, method, enabledItems, catalog, dists);
    if (score !== null) {
      scoredRows.push({ player: p, score });
    }
  }

  if (!scoredRows.length) {
    const emptyStats = { poolDefault: defaultStats, byLeague: new Map(), otherStats: defaultStats };
    bySig.set(configSig, emptyStats);
    return emptyStats;
  }

  const hasLeagueTier = scoredRows.some((r) => r.player.league_tier !== undefined);
  let anchorRows;
  if (hasLeagueTier) {
    anchorRows = scoredRows.filter(
      (r) => r.player.league_tier === "loaded" && (finiteNum(r.player.minutes) ?? 0) >= 600
    );
  } else {
    const lgRepCount = scoredRows.filter((r) => (finiteNum(r.player.league_avg_rep) ?? 0) > 0).length;
    anchorRows =
      lgRepCount >= 10
        ? scoredRows.filter(
            (r) => (finiteNum(r.player.league_avg_rep) ?? 0) > 0 && (finiteNum(r.player.minutes) ?? 0) >= 600
          )
        : scoredRows.filter(
            (r) => (finiteNum(r.player.club_rep) ?? 0) > 0 && (finiteNum(r.player.minutes) ?? 0) >= 600
          );
  }
  if (anchorRows.length < 10) {
    anchorRows = scoredRows;
  }

  const poolMoments = computeMeanAndVariance(anchorRows.map((r) => r.score));
  const muPool = poolMoments ? poolMoments.mean : 50;
  const sdPool = poolMoments ? Math.max(1.0, Math.sqrt(poolMoments.variance)) : 15;
  const poolDefault = { mu: muPool, sd: sdPool };

  const scoresByLeague = new Map();
  for (const row of anchorRows) {
    const p = row.player;
    const isLoadedAnchor =
      p.league_tier !== undefined
        ? p.league_tier === "loaded"
        : (finiteNum(p.league_avg_rep) ?? 0) > 0;
    if (!isLoadedAnchor) continue;
    const lg = p.league;
    if (!lg) continue;
    let arr = scoresByLeague.get(lg);
    if (!arr) {
      arr = [];
      scoresByLeague.set(lg, arr);
    }
    arr.push(row.score);
  }

  const byLeague = new Map();
  for (const [lg, scores] of scoresByLeague.entries()) {
    const n = scores.length;
    if (n < 3) continue;
    const moments = computeMeanAndVariance(scores);
    const mu = (n * moments.mean + 5.0 * muPool) / (n + 5.0);
    const sd = Math.max(1.0, Math.sqrt((n * moments.variance + 5.0 * sdPool ** 2) / (n + 5.0)));
    byLeague.set(lg, { mu, sd });
  }

  const otherScores = scoredRows
    .filter((r) => r.player.league_tier === "other" && (finiteNum(r.player.minutes) ?? 0) >= 600)
    .map((r) => r.score);
  let otherStats = poolDefault;
  if (otherScores.length >= 3) {
    const n = otherScores.length;
    const moments = computeMeanAndVariance(otherScores);
    const mu = (n * moments.mean + 10.0 * muPool) / (n + 10.0);
    const sd = Math.max(1.0, Math.sqrt((n * moments.variance + 10.0 * sdPool ** 2) / (n + 10.0)));
    otherStats = { mu, sd };
  }

  const result = { poolDefault, byLeague, otherStats };
  bySig.set(configSig, result);
  return result;
}

export function computeProjectedLeagueScore(
  player,
  baseScore,
  meta = state.meta,
  poolStats = null,
  posGroup = null
) {
  const target = getActiveLeagueTarget(meta);
  const leagueTier = player?.league_tier ?? null;
  const repSource = player?.league_rep_source ?? null;
  const inferredLeague = player?.inferred_league ?? null;
  const trackingReliable = player?.tracking_reliable !== false;
  const isProxy = leagueTier === "other";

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
    sampleTransfers: target.sampleTransfers,
    ratingTransfers: target.ratingTransfers,
    outputTransfers: target.outputTransfers,
    modelVersion: target.modelVersion,
    isProxy,
    leagueTier,
    repSource,
    inferredLeague,
    trackingReliable,
  };
  if (target.rep == null || target.rep <= 0) return empty;

  let originRep = null;
  if (player?.league_tier !== undefined) {
    if (player.league_tier === "free_agent") return empty;
    const lgRep = finiteNum(player.league_avg_rep);
    const proxyRep = finiteNum(player.league_rep_proxy);
    originRep = lgRep != null && lgRep > 0 ? lgRep : proxyRep != null && proxyRep > 0 ? proxyRep : null;
  } else {
    const lgRep = finiteNum(player?.league_avg_rep);
    const clubRep = finiteNum(player?.club_rep);
    originRep = lgRep != null && lgRep > 0 ? lgRep : clubRep != null && clubRep > 0 ? clubRep : null;
  }
  if (originRep == null || !Number.isFinite(originRep) || originRep <= 0) return empty;

  const isLoaded =
    player?.league_tier !== undefined
      ? player.league_tier === "loaded"
      : (finiteNum(player?.league_avg_rep) ?? 0) > 0;
  const isSameLeague = Boolean(isLoaded && target.league && player?.league === target.league);
  const s1 = finiteNum(baseScore);
  const gx1 = finiteNum(player?.npxg_xa_p90);
  const rat1 = finiteNum(player?.avg_rating);

  if (isSameLeague) {
    return {
      projScore: s1 != null ? roundTo(s1, 1) : null,
      projDelta: s1 != null ? 0.0 : null,
      projGx: gx1 != null ? roundTo(gx1, 3) : null,
      projRating: rat1 != null ? roundTo(rat1, 2) : null,
      effRep: originRep,
      targetRep: target.rep,
      targetLeague: target.league,
      isOverride: target.isOverride,
      stepUpK: 0,
      diffRep: 0,
      isSameLeague: true,
      verdict: { label: "Same League", tone: "neutral" },
      sampleTransfers: target.sampleTransfers,
      ratingTransfers: target.ratingTransfers,
      outputTransfers: target.outputTransfers,
      modelVersion: target.modelVersion,
      isProxy: false,
      leagueTier,
      repSource,
      inferredLeague,
      trackingReliable,
    };
  }

  const diffRep = Math.round(target.rep - originRep);
  const dk = clamp((target.rep - originRep) / 1000, -4.0, 4.0);
  const mins = Math.max(0, finiteNum(player?.minutes) ?? 900.0);
  const playerClubRep = finiteNum(player?.club_rep);
  const c1 =
    playerClubRep != null && playerClubRep > 0
      ? clamp((playerClubRep - originRep) / 1000, -2.5, 2.5)
      : 0.0;
  const targetClubRep = finiteNum(target.targetClubRep);
  const c2 =
    targetClubRep != null && targetClubRep > 0
      ? clamp((targetClubRep - target.rep) / 1000, -2.5, 2.5)
      : 0.0;

  const pos = resolvePlayerPosGroup(player, posGroup);
  const fam = POSITION_FAMILIES[pos] || "MID";
  const stats = poolStats || {
    poolDefault: { mu: 50, sd: 15 },
    byLeague: new Map(),
    otherStats: { mu: 50, sd: 15 },
  };

  let projScore = null;
  let projDelta = null;
  if (s1 != null) {
    const sm = target.scoreModel;
    const wm = mins / (mins + (finiteNum(sm.mins_prior) || 450));
    const originStats =
      player?.league_tier === "other"
        ? stats.otherStats || stats.poolDefault
        : isLoaded
          ? stats.byLeague?.get(player?.league) ?? stats.poolDefault
          : stats.poolDefault;
    const targetStats = stats.byLeague?.get(target.league) ?? stats.poolDefault;
    const z1 = (s1 - originStats.mu) / Math.max(originStats.sd, 1.0);
    const bDk = finiteNum(sm.dk_by_fam?.[fam]) ?? -0.03;
    const b0 = finiteNum(sm.b0) ?? 0.04;
    const bS = finiteNum(sm.b_s) ?? 0.48;
    const bC1 = finiteNum(sm.b_c1) ?? -0.18;
    const bC2 = finiteNum(sm.b_c2) ?? 0.37;
    const z2Hat = b0 + bS * z1 * wm + bDk * dk + bC1 * c1 + bC2 * c2;
    projScore = roundTo(clamp(targetStats.mu + Math.max(targetStats.sd, 1.0) * z2Hat, 0.0, 100.0), 1);
    projDelta = roundTo(projScore - s1, 1);
  }

  let projRating = null;
  if (rat1 != null) {
    const rm = target.ratingModel;
    const posMu = finiteNum(rm.pos_means?.[pos]) ?? 6.801;
    const mu1 = (isLoaded ? finiteNum(rm.lg_pos_means?.[pos]?.[player?.league]) : null) ?? posMu;
    const mu2 = finiteNum(rm.lg_pos_means?.[pos]?.[target.league]) ?? posMu;
    const wm = mins / (mins + (finiteNum(rm.mins_prior) || 450));
    const b0 = finiteNum(rm.b0) ?? 0.0;
    const bS = finiteNum(rm.b_s) ?? 0.35;
    const bDk = finiteNum(rm.b_dk) ?? -0.025;
    const bC1 = finiteNum(rm.b_c1) ?? 0.0;
    const bC2 = finiteNum(rm.b_c2) ?? 0.044;
    projRating = roundTo(
      clamp(mu2 + b0 + bS * (rat1 - mu1) * wm + bDk * dk + bC1 * c1 + bC2 * c2, 5.0, 9.5),
      2
    );
  }

  let projGx = null;
  if (gx1 != null) {
    if (gx1 === 0) {
      projGx = 0;
    } else if (pos === "GK" || fam === "GK") {
      projGx = roundTo(gx1, 3);
    } else {
      const gm = target.gxModel;
      const eps = finiteNum(gm.eps) || 0.03;
      const posMu = finiteNum(gm.pos_means?.[pos]) ?? 0.218;
      const mu1 = (isLoaded ? finiteNum(gm.lg_pos_means?.[pos]?.[player?.league]) : null) ?? posMu;
      const mu2 = finiteNum(gm.lg_pos_means?.[pos]?.[target.league]) ?? posMu;
      const wm = mins / (mins + (finiteNum(gm.mins_prior) || 450));
      const b0 = finiteNum(gm.b0) ?? 0.0;
      const bS = finiteNum(gm.b_s) ?? 0.51;
      const bDk = finiteNum(gm.b_dk) ?? -0.089;
      const bC1 = finiteNum(gm.b_c1) ?? -0.04;
      const bC2 = finiteNum(gm.b_c2) ?? 0.066;
      const lx1 = Math.log((Math.max(0, gx1) + eps) / (mu1 + eps));
      const lx2 = b0 + bS * lx1 * wm + bDk * dk + bC1 * c1 + bC2 * c2;
      projGx = roundTo(Math.max(0.0, (mu2 + eps) * Math.exp(clamp(lx2, -3.0, 3.0)) - eps), 3);
    }
  }

  let verdict;
  if (diffRep <= -250) verdict = { label: "Step Down", tone: "pos" };
  else if (diffRep < 250) verdict = { label: "Similar Tier", tone: "neutral" };
  else if (diffRep < 1200) verdict = { label: "Small Step Up", tone: "good" };
  else if (diffRep < 2200) verdict = { label: "Moderate Step Up", tone: "warn" };
  else verdict = { label: "Big Step Risk", tone: "risk" };

  return {
    projScore,
    projDelta,
    projGx,
    projRating,
    effRep: originRep,
    targetRep: target.rep,
    targetLeague: target.league,
    isOverride: target.isOverride,
    stepUpK: dk,
    diffRep,
    isSameLeague: false,
    verdict,
    sampleTransfers: target.sampleTransfers,
    ratingTransfers: target.ratingTransfers,
    outputTransfers: target.outputTransfers,
    modelVersion: target.modelVersion,
    isProxy,
    leagueTier,
    repSource,
    inferredLeague,
    trackingReliable,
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
  const score = scorePlayerEnabledItems(player, dataset, baseline, method, enabledItems, catalog);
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
  const poolStats = getActivePoolTranslationStats(dataset, baseline, cfg);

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

    const activeScore = computeWeightedScoreFromItems(enabledItems, (item) => rawScores.get(item.key));
    const proj = computeProjectedLeagueScore(p, activeScore, state.meta, poolStats, dataset.position);

    out.push({
      ...p,
      active_pcts: activePcts,
      active_score: activeScore,
      proj_active_score: proj.projScore,
      proj_active_delta: proj.projDelta,
      proj_active_target: proj.targetLeague,
      proj_active_is_proxy: proj.isProxy,
      proj_active_is_same_league: proj.isSameLeague,
      proj_active_rep_source: proj.repSource,
      proj_active_inferred_league: proj.inferredLeague,
      proj_active_eff_rep: proj.effRep,
      proj_active_tracking_reliable: proj.trackingReliable,
    });
  }

  return { rows: out, baseline };
}
