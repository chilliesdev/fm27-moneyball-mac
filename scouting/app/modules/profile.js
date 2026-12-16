import { POS_LABELS, collator, getMetricDescription } from "./constants.js";
import { els, saveShortlist, seasonEndYear, state } from "./state.js";
import { getProfileDisplayMetrics, renderPlayerProgression, renderRadar } from "./charts.js";
import { readScalarFilters } from "./filters.js";
import {
  computeProjectedLeagueScore,
  getActivePoolTranslationStats,
  getActiveScoreConfig,
  getActiveScoreMeta,
  getBaselinePool,
  getPlayerMetricPct,
  resolvePlayerActiveScore,
} from "./scoring.js";
import {
  clubImgUrl,
  clubNameOf,
  escapeHtml,
  formatHeightFeet,
  formatMoney,
  formatPlayerValue,
  formatStat,
  normalizeSearchText,
  parsePlayerPositions,
  pctClass,
  personImgUrl,
  playerName,
  showToast,
} from "./utils.js";

let deferredProgressionTimer = null;

function resetProgressionUi(preserveProgressionMetric = false) {
  if (els.progressionChart) els.progressionChart.hidden = true;
  if (els.dialogProgressionMetric) {
    if (!preserveProgressionMetric) els.dialogProgressionMetric.value = "";
    els.dialogProgressionMetric.hidden = true;
  }
  if (els.dialogProgressionEmpty) {
    els.dialogProgressionEmpty.hidden = true;
    els.dialogProgressionEmpty.textContent = "";
  }
  for (const id of ["dialog-progression-loading", "dialog-progression-note"]) {
    const el = document.getElementById(id);
    if (el) {
      el.hidden = true;
      el.textContent = "";
    }
  }
}

function showPlayerModal(dialogBody, preserveScroll = false) {
  if (dialogBody && !preserveScroll) dialogBody.scrollTop = 0;
  els.playerDialog.showModal();
  // Reset after showModal() because Chromium ignores scrollTop writes while <dialog> is display: none.
  if (dialogBody && !preserveScroll) dialogBody.scrollTop = 0;
}

function renderProfileFacts(element, facts) {
  element.innerHTML = facts
    .map((item) => {
      if (Array.isArray(item)) {
        const [label, value] = item;
        return `<div><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value ?? "—")}</dd></div>`;
      }
      const { label, value, html } = item;
      const body = html !== undefined ? html : escapeHtml(value ?? "—");
      return `<div><dt>${escapeHtml(label)}</dt><dd>${body}</dd></div>`;
    })
    .join("");
}

function getOrderedTableRows() {
  if (state.tabulatorTable) {
    try {
      const rows = state.tabulatorTable.getData("active");
      if (Array.isArray(rows) && rows.length) return rows;
    } catch {
      // Fallback to state.filtered
    }
  }
  return state.filtered || [];
}

function updatePrevNextButtons(player, dataset, season = state.season) {
  if (!els.dialogPrevPlayer || !els.dialogNextPlayer) return;
  const sameContext =
    Boolean(dataset) && dataset.position === state.pos && (season ?? state.season) === state.season;
  const rows = sameContext ? getOrderedTableRows() : [];
  const idx = rows.findIndex((r) => r.uid === player.uid);
  const canStep = sameContext && idx >= 0 && rows.length > 1;
  els.dialogPrevPlayer.disabled = !canStep || idx <= 0;
  els.dialogNextPlayer.disabled = !canStep || idx >= rows.length - 1;
  if (!sameContext || idx < 0) {
    els.dialogPrevPlayer.title = "Player is not in the current filtered table";
    els.dialogNextPlayer.title = "Player is not in the current filtered table";
  } else {
    els.dialogPrevPlayer.title = idx <= 0 ? "At first player in table" : "Previous player in table (Left Arrow)";
    els.dialogNextPlayer.title = idx >= rows.length - 1 ? "At last player in table" : "Next player in table (Right Arrow)";
  }
  if (els.dialogRowPos) {
    if (sameContext && idx >= 0) {
      els.dialogRowPos.textContent = `${idx + 1} / ${rows.length}`;
      els.dialogRowPos.hidden = false;
    } else {
      els.dialogRowPos.textContent = "";
      els.dialogRowPos.hidden = true;
    }
  }
}

export function stepPlayerDialog(delta, loadPositionFn) {
  const active = state.activeProfile;
  if (!active?.dataset) return;
  if (active.dataset.position !== state.pos || (active.season ?? state.season) !== state.season) return;
  const rows = getOrderedTableRows();
  const idx = rows.findIndex((r) => r.uid === active.player.uid);
  const next = rows[idx + delta];
  if (!next) return;
  openPlayerDialog(next, active.dataset, active.season, loadPositionFn, {
    preserveCompare: true,
    preserveScroll: true,
    preserveProgressionMetric: true,
    extraComparePlayers: (state.activeComparePlayers || []).slice(),
  });
}

export function openPlayerDialog(player, dataset, season = state.season, loadPositionFn, options = {}) {
  const prevCompare =
    options?.compareUid !== undefined
      ? options.compareUid
      : options?.preserveCompare
        ? els.dialogCompareSelect?.value
        : undefined;
  state.activeProfile = { player, dataset, season };
  state.dialogOpenToken += 1;
  const openToken = state.dialogOpenToken;
  if (deferredProgressionTimer) {
    clearTimeout(deferredProgressionTimer);
    deferredProgressionTimer = null;
  }
  updatePrevNextButtons(player, dataset, season);
  const dialogBody = els.playerDialog?.querySelector(".dialog-body");

  const scalar = readScalarFilters();
  const baseline = dataset
    ? getBaselinePool(dataset, scalar.minMins, scalar.minRep, scalar.dynamicPct, {
        agePeerPct: scalar.agePeerPct,
        shrinkRates: scalar.shrinkRates,
      })
    : null;

  els.dialogPlayerImg.src = personImgUrl(player);
  els.dialogPlayerImg.alt = playerName(player);
  els.dialogClubImg.src = clubImgUrl(player.club_img_id || player.club_uid, clubNameOf(player));
  els.dialogClubImg.alt = clubNameOf(player);
  els.dialogName.textContent = playerName(player);
  els.dialogCopyName.disabled = !player.name;
  els.dialogMeta.textContent = [clubNameOf(player), player.league].filter(Boolean).join(" · ");

  const resolvedScore = dataset
    ? resolvePlayerActiveScore(player, dataset, baseline)
    : { score: null, hasScoreContext: false, meta: null };
  const poolStats = dataset
    ? getActivePoolTranslationStats(dataset, baseline, getActiveScoreConfig(dataset))
    : null;
  const proj = computeProjectedLeagueScore(player, resolvedScore.score, state.meta, poolStats, dataset?.position);

  if (els.dialogScorePill) {
    if (dataset) {
      const rawScore = resolvedScore.score;
      const meta = resolvedScore.meta;
      const shortRole = meta?.label === "Overall Moneyball Score" ? "Overall" : meta?.label || "";
      const methodSuffix = meta?.method && meta.method !== "percentile" ? ` · ${meta.methodLabel}` : "";
      const fullContext = meta ? `${meta.label} (${meta.methodLabel})` : "Role Score";
      if (rawScore != null && rawScore !== "" && Number.isFinite(Number(rawScore))) {
        const numScore = Number(rawScore);
        els.dialogScorePill.textContent = `Score ${numScore.toFixed(1)}${shortRole ? ` · ${shortRole}` : ""}${methodSuffix}`;
        els.dialogScorePill.title = fullContext;
        els.dialogScorePill.setAttribute("aria-label", `Score ${numScore.toFixed(1)} — ${fullContext}`);
        els.dialogScorePill.className = `pct-pill ${pctClass(Math.round(numScore))}`;
        els.dialogScorePill.hidden = false;
      } else {
        els.dialogScorePill.textContent = "Score —";
        els.dialogScorePill.title = `${fullContext} unavailable (missing required metrics)`;
        els.dialogScorePill.setAttribute("aria-label", `Score unavailable — ${fullContext}`);
        els.dialogScorePill.className = "pct-pill pct-mid is-unavailable";
        els.dialogScorePill.hidden = false;
      }
    } else {
      els.dialogScorePill.hidden = true;
    }
  }

  if (els.dialogProjPill) {
    if (dataset && proj.projScore != null) {
      const lgLabel = proj.targetLeague || "League";
      const deltaPart =
        proj.projDelta != null && proj.projDelta !== 0
          ? ` (${proj.projDelta > 0 ? "+" : ""}${proj.projDelta.toFixed(1)})`
          : "";
      const proxyNote = proj.isProxy
        ? ` [Proxy Tier${proj.inferredLeague ? `: ${proj.inferredLeague}` : ""}]`
        : "";
      els.dialogProjPill.textContent = `Proj ${proj.projScore.toFixed(1)}${deltaPart}`;
      els.dialogProjPill.title = `Projected in ${lgLabel}: ${proj.projScore.toFixed(1)}${deltaPart}${proxyNote}`;
      els.dialogProjPill.setAttribute(
        "aria-label",
        `Projected in ${lgLabel} ${proj.projScore.toFixed(1)}${deltaPart}${proxyNote}`
      );
      els.dialogProjPill.className = `pct-pill dialog-proj-pill ${pctClass(Math.round(proj.projScore))}`;
      els.dialogProjPill.hidden = false;
    } else {
      els.dialogProjPill.hidden = true;
    }
  }

  const endYr = seasonEndYear();
  const contractRaw = player.contract_end || "";
  const contractYr = Number(String(contractRaw).slice(0, 4));
  const contractExpiring = Boolean(contractRaw && Number.isFinite(contractYr) && contractYr > 0 && contractYr <= endYr);
  const contractFact = contractExpiring
    ? {
        label: "Contract Ends",
        html: `<span class="contract-expiring" title="Contract expiring soon">${escapeHtml(contractRaw)}</span>`,
      }
    : ["Contract Ends", contractRaw || "—"];

  const accomplishedList = parsePlayerPositions(player.accomplished);
  const secondNations = String(player.second_nations || "")
    .split(";")
    .map((s) => s.trim())
    .filter(Boolean);
  const hgNations = String(player.hg_nations || "")
    .split(";")
    .map((s) => s.trim())
    .filter(Boolean);
  const hgParts = [];
  if (player.hg_managed_club) hgParts.push("Club");
  if (hgNations.length) hgParts.push(hgNations.join(", "));
  const traitsList = String(player.traits || "")
    .split(";")
    .map((s) => s.trim())
    .filter(Boolean);

  let clauseFact = null;
  if (player.release_clause != null && Number(player.release_clause) > 0) {
    const clauseParts = [formatMoney(player.release_clause)];
    if (player.release_clause_type) clauseParts.push(player.release_clause_type);
    if (player.clause_active_trigger) clauseParts.push(`Active: ${player.clause_active_trigger}`);
    else if (player.bargain_clause && player.clause_discount_pct != null) {
      clauseParts.push(`-${Number(player.clause_discount_pct).toFixed(0)}% vs Value`);
    }
    const clsHtml =
      player.clause_active_trigger || player.bargain_clause
        ? `<span class="contract-expiring">${escapeHtml(clauseParts.join(" · "))}</span>`
        : escapeHtml(clauseParts.join(" · "));
    clauseFact = { label: "Release Clause", html: clsHtml };
  }

  const clubCtxParts = [];
  if (player.club_league_pos != null && player.club_league_size != null) {
    clubCtxParts.push(`Pos ${player.club_league_pos}/${player.club_league_size}`);
  }
  if (player.club_ppg != null) clubCtxParts.push(`${Number(player.club_ppg).toFixed(2)} PPG`);
  if (player.club_est_poss_pct != null) clubCtxParts.push(`Est ${Number(player.club_est_poss_pct).toFixed(0)}% Poss`);

  let injuryFact = null;
  if (player.injuries_total != null) {
    const risk = player.injury_risk || "Low";
    const causePart =
      player.injuries_match != null && player.injuries_training != null
        ? `, ${player.injuries_match} match / ${player.injuries_training} train`
        : "";
    const summary = `${risk} (${player.injuries_total} total, ${player.injuries_major ?? 0} major, ${player.injuries_12m ?? 0} in 12m${causePart})`;
    injuryFact = ["Injury Risk", summary];
  }

  renderProfileFacts(els.dialogProfileFacts, [
    ["Age", player.age],
    ["Nationality", player.nation || "—"],
    ...(secondNations.length ? [["Second Nations", secondNations.join(", ")]] : []),
    ...(hgParts.length ? [["Home-Grown", hgParts.join(" · ")]] : []),
    ["Height", formatHeightFeet(player.height_cm)],
    ["Preferred Foot", player.foot || "—"],
    ["Natural Positions", parsePlayerPositions(player.positions).join(", ") || "—"],
    ...(accomplishedList.length ? [["Accomplished", accomplishedList.join(", ")]] : []),
    ["Transfer Value", formatPlayerValue(player)],
    ["Weekly Wage", formatMoney(player.wage)],
    contractFact,
    ...(clauseFact ? [clauseFact] : []),
    ...(player.club_option_ext ? [["Club Option", "Optional Extension"]] : []),
    ...(player.on_loan ? [["On Loan From", player.loan_parent || "—"]] : []),
    ...(player.club_join_date
      ? [
          [
            "Joined Club",
            player.club_tenure_yrs != null
              ? `${player.club_join_date} (${Number(player.club_tenure_yrs).toFixed(1)} yrs)`
              : player.club_join_date,
          ],
        ]
      : []),
    ...(clubCtxParts.length ? [["Club Context", clubCtxParts.join(" · ")]] : []),
    ...(injuryFact ? [injuryFact] : []),
    ...(player.last_injury ? [["Last Injury", player.last_injury]] : []),
    ...(player.suspended ? [["Discipline", "Currently Suspended"]] : []),
    ...(traitsList.length ? [["Player Traits", traitsList.join(", ")]] : []),
  ]);

  if (els.dialogRolesSection && els.dialogRoleScores) {
    const rolesHeading = document.getElementById("dialog-roles-heading");
    if (rolesHeading) {
      rolesHeading.textContent = "Role Fit Breakdown (Global %)";
    }
    const roleEntries = [];
    if (dataset && player.score_overall != null && player.score_overall !== "" && Number.isFinite(Number(player.score_overall))) {
      roleEntries.push(["Overall", Number(player.score_overall)]);
    }
    for (const [slug, info] of Object.entries(dataset?.roles || {})) {
      const val = player[`score_${slug}`];
      if (val != null && val !== "" && Number.isFinite(Number(val))) {
        roleEntries.push([info.label, Number(val)]);
      }
    }
    if (roleEntries.length) {
      roleEntries.sort((a, b) => b[1] - a[1]);
      els.dialogRolesSection.hidden = false;
      renderProfileFacts(
        els.dialogRoleScores,
        roleEntries.map(([label, score]) => [label, score.toFixed(1)])
      );
    } else {
      els.dialogRolesSection.hidden = true;
    }
  }

  if (els.dialogTranslationSection && els.dialogTranslationCard) {
    if (proj.targetRep != null && proj.effRep != null) {
      const targetLg = proj.targetLeague || state.meta?.club_league || state.meta?.club_short_name || "Your League";
      if (els.dialogTranslationHeading) {
        els.dialogTranslationHeading.textContent = `League Translation · ${targetLg}`;
      }
      const verdict = proj.verdict || { label: "Tier Match", tone: "neutral" };
      const diffRep = proj.diffRep ?? 0;
      const repDeltaStr = proj.isSameLeague
        ? "Same league"
        : diffRep > 0
          ? `+${diffRep} rep step up`
          : diffRep < 0
            ? `${diffRep} rep step down`
            : "Equal rep";

      const repRounded = Math.round(proj.effRep);
      const proxySourceHints = {
        hist_comp: `Estimated from club history (${proj.inferredLeague || "inferred league"})`,
        loaded_nat_cap: "Capped below loaded domestic league tier",
        nat_top: "Estimated from nation top-division club peers",
        nat_lower: "Estimated from nation club peers",
        club_fallback: "Estimated from club reputation",
      };
      const proxyLabel = proj.inferredLeague
        ? `Proxy Tier · Est. ~${repRounded} · ${proj.inferredLeague}`
        : `Proxy Tier · Est. ~${repRounded}`;
      const proxyTip = proxySourceHints[proj.repSource] || "Estimated proxy tier for unloaded league";
      const proxyBadgeHtml = proj.isProxy
        ? `<span class="trans-proxy-badge" title="${escapeHtml(proxyTip)}">${escapeHtml(proxyLabel)}</span>`
        : "";

      const maxRepScale = Math.max(proj.targetRep, proj.effRep, 9500);
      const playerPct = Math.max(4, Math.min(100, (proj.effRep / maxRepScale) * 100));
      const targetPct = Math.max(4, Math.min(100, (proj.targetRep / maxRepScale) * 100));

      const finiteVal = (v) =>
        v !== null && v !== undefined && v !== "" && Number.isFinite(Number(v)) ? Number(v) : null;

      const formatDeltaChip = (delta, decimals = 1) => {
        if (delta == null || !Number.isFinite(Number(delta))) return "";
        const d = Number(delta);
        if (Math.abs(d) < 1e-6) return `<span class="trans-delta is-flat">0</span>`;
        const cls = d > 0 ? "is-pos" : "is-neg";
        return `<span class="trans-delta ${cls}">${d > 0 ? "+" : ""}${d.toFixed(decimals)}</span>`;
      };

      const rowsHtml = [];
      const curScore = finiteVal(resolvedScore.score);
      if (curScore != null && proj.projScore != null) {
        rowsHtml.push(`
          <div class="trans-row">
            <span class="trans-metric">Role Score</span>
            <span class="trans-before">${curScore.toFixed(1)}</span>
            <span class="trans-arrow" aria-hidden="true">→</span>
            <span class="trans-after"><span class="pct-pill ${pctClass(Math.round(proj.projScore))}">${proj.projScore.toFixed(1)}</span> ${formatDeltaChip(proj.projDelta, 1)}</span>
          </div>
        `);
      } else if (dataset) {
        rowsHtml.push(`
          <div class="trans-row">
            <span class="trans-metric">Role Score</span>
            <span class="trans-before is-unavailable">${curScore != null ? curScore.toFixed(1) : "—"}</span>
            <span class="trans-arrow" aria-hidden="true">→</span>
            <span class="trans-after"><span class="pct-pill pct-mid is-unavailable">—</span></span>
          </div>
        `);
      }

      const curGx = finiteVal(player.npxg_xa_p90);
      const deltaGx = curGx != null && proj.projGx != null ? proj.projGx - curGx : null;
      const beforeGxText = formatStat("npxg_xa_p90", curGx);
      const afterGxText = formatStat("proj_npxg_xa_p90", proj.projGx);
      rowsHtml.push(`
        <div class="trans-row">
          <span class="trans-metric">np-xG+xA / 90</span>
          <span class="trans-before${beforeGxText === "—" ? " is-unavailable" : ""}">${beforeGxText}</span>
          <span class="trans-arrow" aria-hidden="true">→</span>
          <span class="trans-after"><strong${afterGxText === "—" ? ' class="is-unavailable"' : ""}>${afterGxText}</strong> ${formatDeltaChip(deltaGx, 2)}</span>
        </div>
      `);

      const curRat = finiteVal(player.avg_rating);
      const deltaRat = curRat != null && proj.projRating != null ? proj.projRating - curRat : null;
      const beforeRatText = formatStat("avg_rating", curRat);
      const afterRatText = formatStat("proj_avg_rating", proj.projRating);
      rowsHtml.push(`
        <div class="trans-row">
          <span class="trans-metric">Avg Rating</span>
          <span class="trans-before${beforeRatText === "—" ? " is-unavailable" : ""}">${beforeRatText}</span>
          <span class="trans-arrow" aria-hidden="true">→</span>
          <span class="trans-after"><strong${afterRatText === "—" ? ' class="is-unavailable"' : ""}>${afterRatText}</strong> ${formatDeltaChip(deltaRat, 2)}</span>
        </div>
      `);

      const quickMeHtml = !proj.trackingReliable
        ? `<p class="trans-quickme-note"><strong>Partial Quick-ME:</strong> Tracking stats unavailable for this club — shown as — and omitted from role score.</p>`
        : "";

      const baseCalText =
        proj.sampleTransfers > 0
          ? `v2 empirical RTM + league-tier + club-context model calibrated on ${proj.sampleTransfers.toLocaleString()} cross-league transfers (450-min shrinkage prior).`
          : `v2 empirical RTM + league-tier + club-context model (450-min shrinkage prior).`;
      const proxyCalNote = proj.isProxy
        ? ` Unloaded origin uses proxy tier (${proj.inferredLeague ? `${proj.inferredLeague}, ` : ""}source: ${proj.repSource || "proxy"}).`
        : "";
      const calText = `${baseCalText}${proxyCalNote}`;

      els.dialogTranslationCard.innerHTML = `
        <div class="trans-head">
          <div class="trans-badges">
            <span class="trans-verdict is-${escapeHtml(verdict.tone)}">${escapeHtml(verdict.label)}</span>
            ${proxyBadgeHtml}
          </div>
          <span class="trans-gap-text">${escapeHtml(repDeltaStr)}</span>
        </div>
        <div class="trans-tiers" aria-label="League reputation comparison">
          <div class="trans-tier-bar">
            <span class="trans-tier-label">${escapeHtml(player.league || "Current")}</span>
            <div class="trans-track"><div class="trans-fill is-player" style="inline-size:${playerPct.toFixed(1)}%"></div></div>
            <span class="trans-tier-val">${proj.isProxy ? `~${repRounded}` : repRounded}</span>
          </div>
          <div class="trans-tier-bar">
            <span class="trans-tier-label">${escapeHtml(targetLg)}</span>
            <div class="trans-track"><div class="trans-fill is-target" style="inline-size:${targetPct.toFixed(1)}%"></div></div>
            <span class="trans-tier-val">${Math.round(proj.targetRep)}</span>
          </div>
        </div>
        <div class="trans-grid">${rowsHtml.join("")}</div>
        ${quickMeHtml}
        <details class="trans-details">
          <summary>Model calibration</summary>
          <p class="trans-cal-note">${escapeHtml(calText)}</p>
        </details>
      `;
      els.dialogTranslationSection.hidden = false;
    } else {
      els.dialogTranslationSection.hidden = true;
    }
  }

  const seasonLabel = season || state.meta?.season;
  els.dialogSeasonHeading.textContent = seasonLabel ? `League Season Stats · ${seasonLabel}` : "League Season Stats";
  const seasonStats = [
    ["apps", "Appearances"],
    ["starts", "Starts"],
    ["minutes", "Minutes"],
    ["goals", "Goals"],
    ["assists", "Assists"],
    ["avg_rating", "Average Rating"],
  ];
  if (player.avail_mins_pct != null) {
    seasonStats.push(["avail_mins_pct", "Available Mins %"]);
  }
  if (player.cont_minutes != null && Number(player.cont_minutes) > 0) {
    seasonStats.push(["cont_minutes", "Continental Mins"], ["cont_avg_rating", "Continental Rating"]);
  }
  if (player.intl_minutes != null && Number(player.intl_minutes) > 0) {
    seasonStats.push(["intl_minutes", "Intl Mins"], ["intl_avg_rating", "Intl Rating"]);
  }
  if (player.big_game_rating != null) {
    seasonStats.push(["big_game_rating", "Big-Game Rating"]);
  }
  if (player.home_rating != null && player.away_rating != null) {
    seasonStats.push(["home_rating", "Home Rating"], ["away_rating", "Away Rating"]);
  }
  if (dataset?.position === "GK") {
    seasonStats.push(["save_pct", "Save %"], ["clean_sheet_pct", "Clean Sheet %"]);
  }
  const hasSeasonStats = player.minutes != null;
  els.dialogSeasonEmpty.hidden = hasSeasonStats;
  els.dialogSeasonStats.hidden = !hasSeasonStats;
  renderProfileFacts(
    els.dialogSeasonStats,
    seasonStats.map(([key, label]) => [label, formatStat(key, player[key])])
  );

  const isSaved = Boolean(state.shortlist[player.uid]);
  els.dialogShortlistBtn.textContent = isSaved ? "Remove from Shortlist" : "Add to Shortlist";
  if (els.dialogPinCompare) {
    const isPinned = state.pinnedCompare?.uid === player.uid;
    els.dialogPinCompare.textContent = isPinned ? "Unpin Compare" : "Pin Compare";
    els.dialogPinCompare.setAttribute("aria-pressed", String(isPinned));
    els.dialogPinCompare.hidden = !dataset;
  }
  if (els.dialogPinBanner) {
    const crossPin =
      dataset && state.pinnedCompare && state.pinnedCompare.position !== dataset.position ? state.pinnedCompare : null;
    if (crossPin) {
      els.dialogPinBanner.innerHTML = `<span>Pinned: <strong>${escapeHtml(playerName(crossPin.player))}</strong> (${escapeHtml(crossPin.position)})</span> <button type="button" class="btn-link" id="btn-clear-cross-pin">Unpin</button>`;
      els.dialogPinBanner.hidden = false;
      els.dialogPinBanner.querySelector("#btn-clear-cross-pin")?.addEventListener("click", () => {
        state.pinnedCompare = null;
        els.dialogPinBanner.hidden = true;
        showToast("Unpinned comparison player");
      });
    } else {
      els.dialogPinBanner.hidden = true;
      els.dialogPinBanner.innerHTML = "";
    }
  }
  els.dialogRadarPanel.hidden = !dataset;
  els.dialogProfileMetrics.hidden = !dataset;
  if (!dataset) {
    state.activeComparePlayers = [];
    resetProgressionUi(options?.preserveProgressionMetric);
    showPlayerModal(dialogBody, options?.preserveScroll);
    return;
  }

  const hullPool = dataset.players.filter((p) => p.is_hull && p.uid !== player.uid);
  const managedSquad = season === state.season ? state.meta?.hull_squad : null;
  const hullOther = (managedSquad || []).filter(
    (p) => p.uid !== player.uid && !hullPool.some((h) => h.uid === p.uid)
  );
  const seenCompareUids = new Set([player.uid, ...hullPool.map((h) => h.uid), ...hullOther.map((h) => h.uid)]);
  const pinnedCmp =
    state.pinnedCompare &&
    state.pinnedCompare.position === dataset.position &&
    !seenCompareUids.has(state.pinnedCompare.player.uid)
      ? state.pinnedCompare.player
      : null;
  if (pinnedCmp) seenCompareUids.add(pinnedCmp.uid);
  const shortlistCompare = dataset.players.filter((p) => {
    if (seenCompareUids.has(p.uid) || !state.shortlist[p.uid]) return false;
    seenCompareUids.add(p.uid);
    return true;
  });
  const extraCompare = (options?.extraComparePlayers || []).filter((p) => {
    if (!p || seenCompareUids.has(p.uid)) return false;
    seenCompareUids.add(p.uid);
    return true;
  });

  const playerByUid = new Map(dataset.players.map((p) => [p.uid, p]));
  for (const h of hullOther) {
    if (!playerByUid.has(h.uid)) playerByUid.set(h.uid, h);
  }

  let compareAddBtn = document.getElementById("dialog-compare-add");
  if (!compareAddBtn && els.dialogCompareSelect) {
    const selectWrap = els.dialogCompareSelect.closest("label");
    if (selectWrap && selectWrap.parentElement) {
      const field = document.createElement("div");
      field.className = "field";
      const lbl = document.createElement("label");
      lbl.htmlFor = els.dialogCompareSelect.id;
      lbl.textContent = "Compare Player";
      const row = document.createElement("div");
      row.className = "role-select-row";
      compareAddBtn = document.createElement("button");
      compareAddBtn.type = "button";
      compareAddBtn.id = "dialog-compare-add";
      compareAddBtn.className = "btn secondary btn-compact";
      compareAddBtn.textContent = "+ Add";
      compareAddBtn.title = "Keep current player in comparison and pick another (max 3)";
      compareAddBtn.setAttribute("aria-label", "Add to compare");
      selectWrap.replaceWith(field);
      row.append(els.dialogCompareSelect, compareAddBtn);
      field.append(lbl, row);
    }
  }

  if (els.dialogCompareSearch) els.dialogCompareSearch.value = "";
  if (els.dialogCompareSearchStatus) els.dialogCompareSearchStatus.hidden = true;
  let compareResultsEl = document.getElementById("dialog-compare-results");
  if (!compareResultsEl && els.dialogCompareSearch?.parentElement) {
    compareResultsEl = document.createElement("div");
    compareResultsEl.id = "dialog-compare-results";
    compareResultsEl.className = "compare-search-results";
    compareResultsEl.hidden = true;
    els.dialogCompareSearch.parentElement.append(compareResultsEl);
  }
  if (compareResultsEl) {
    compareResultsEl.innerHTML = "";
    compareResultsEl.hidden = true;
  }

  const fmtOpt = (p, showClub = true) =>
    `<option value="${escapeHtml(p.uid)}">${escapeHtml(playerName(p))} (${escapeHtml(
      showClub ? clubNameOf(p) : p.positions
    )}, ${p.minutes ?? "—"}m)</option>`;

  let extraCompareList = [];
  const getSelectedCompareObjects = () => {
    const curUid = els.dialogCompareSelect?.value;
    const list = [];
    const seen = new Set([player.uid]);
    const primary = curUid ? playerByUid.get(curUid) : null;
    if (primary && !seen.has(primary.uid)) {
      seen.add(primary.uid);
      list.push(primary);
    }
    for (const ex of extraCompareList) {
      if (ex && !seen.has(ex.uid) && list.length < 3) {
        seen.add(ex.uid);
        list.push(ex);
      }
    }
    return list;
  };

  const rebuildCompareOptions = (searchQuery = "") => {
    const q = normalizeSearchText(searchQuery);
    const allSearchMatches = q
      ? dataset.players.filter(
          (p) =>
            p.uid !== player.uid &&
            normalizeSearchText(`${playerName(p)} ${clubNameOf(p)}`).includes(q)
        )
      : [];
    const searchMatches = allSearchMatches.slice(0, 25);

    const activeSelected = getSelectedCompareObjects();
    const preservedExtra = [...extraCompare];
    const preservedUids = new Set([...seenCompareUids, ...preservedExtra.map((e) => e.uid)]);
    for (const sel of activeSelected) {
      if (sel && !preservedUids.has(sel.uid)) {
        preservedUids.add(sel.uid);
        preservedExtra.push(sel);
      }
    }

    if (els.dialogCompareSearchStatus) {
      if (q) {
        const shownNote = allSearchMatches.length > 5 ? " · Showing top 5 quick-picks" : "";
        els.dialogCompareSearchStatus.textContent = allSearchMatches.length
          ? `${allSearchMatches.length} match${allSearchMatches.length === 1 ? "" : "es"} in ${dataset.position}${shownNote} — Enter to compare ${playerName(searchMatches[0])}`
          : `No matches in ${dataset.position}`;
        els.dialogCompareSearchStatus.hidden = false;
      } else {
        els.dialogCompareSearchStatus.hidden = true;
      }
    }
    if (compareResultsEl) {
      if (q && searchMatches.length) {
        const canAddMore = activeSelected.length < 3;
        const alreadySelectedSet = new Set(activeSelected.map((s) => s.uid));
        compareResultsEl.innerHTML = searchMatches
          .slice(0, 5)
          .map((m) => {
            const already = alreadySelectedSet.has(m.uid);
            const addBtn =
              activeSelected.length > 0
                ? `<button type="button" class="btn-link compare-add-btn" data-cmp-add-uid="${escapeHtml(m.uid)}" ${
                    already || !canAddMore ? "disabled" : ""
                  } title="${
                    already
                      ? "Already in comparison"
                      : canAddMore
                        ? `Add ${escapeHtml(playerName(m))} to comparison (max 3)`
                        : "Max 3 comparison players selected"
                  }" aria-label="Add ${escapeHtml(playerName(m))} to comparison">+</button>`
                : "";
            return `<span class="compare-match-item"><button type="button" class="btn-link compare-match-btn" data-cmp-uid="${escapeHtml(
              m.uid
            )}">${escapeHtml(playerName(m))} (${escapeHtml(clubNameOf(m))})</button>${addBtn}</span>`;
          })
          .join("");
        compareResultsEl.hidden = false;
      } else {
        compareResultsEl.innerHTML = "";
        compareResultsEl.hidden = true;
      }
    }

    const curVal = els.dialogCompareSelect.value;
    els.dialogCompareSelect.innerHTML = [
      `<option value="">No comparison</option>`,
      ...hullPool.map((h) => fmtOpt(h, false)),
      ...(hullOther.length
        ? [`<optgroup label="Managed Squad (Other Pos)">${hullOther.map((h) => fmtOpt(h, false)).join("")}</optgroup>`]
        : []),
      ...(pinnedCmp ? [`<optgroup label="Pinned">${fmtOpt(pinnedCmp)}</optgroup>`] : []),
      ...(preservedExtra.length
        ? [`<optgroup label="Selected">${preservedExtra.map((e) => fmtOpt(e)).join("")}</optgroup>`]
        : []),
      ...(shortlistCompare.length
        ? [`<optgroup label="Shortlisted">${shortlistCompare.map((s) => fmtOpt(s)).join("")}</optgroup>`]
        : []),
      ...(searchMatches.length
        ? [`<optgroup label="Search Matches">${searchMatches.map((m) => fmtOpt(m)).join("")}</optgroup>`]
        : []),
    ].join("");

    if (curVal && [...els.dialogCompareSelect.options].some((o) => o.value === curVal)) {
      els.dialogCompareSelect.value = curVal;
    }
    return searchMatches;
  };

  rebuildCompareOptions("");

  const benchUid = els.benchmark.value;
  const initialExtra = (options?.extraComparePlayers || []).filter((p) => p && p.uid !== player.uid);
  if (options?.preserveCompare && prevCompare === player.uid) {
    const promoted = initialExtra.shift() || null;
    if (promoted && [...els.dialogCompareSelect.options].some((o) => o.value === promoted.uid)) {
      els.dialogCompareSelect.value = promoted.uid;
    } else if (pinnedCmp && pinnedCmp.uid !== player.uid) {
      els.dialogCompareSelect.value = pinnedCmp.uid;
    } else {
      els.dialogCompareSelect.value = "";
    }
  } else if (options?.preserveCompare && prevCompare === "" && pinnedCmp) {
    els.dialogCompareSelect.value = pinnedCmp.uid;
  } else if (
    prevCompare !== undefined &&
    prevCompare !== player.uid &&
    (prevCompare === "" || [...els.dialogCompareSelect.options].some((o) => o.value === prevCompare))
  ) {
    els.dialogCompareSelect.value = prevCompare;
  } else if (pinnedCmp) {
    els.dialogCompareSelect.value = pinnedCmp.uid;
  } else if (benchUid && benchUid !== player.uid && [...els.dialogCompareSelect.options].some((o) => o.value === benchUid)) {
    els.dialogCompareSelect.value = benchUid;
  }

  extraCompareList = initialExtra.filter((p) => p.uid !== els.dialogCompareSelect.value).slice(0, 2);

  const displayMetrics = getProfileDisplayMetrics(dataset);

  const getActiveCompares = () => {
    const list = getSelectedCompareObjects();
    state.activeComparePlayers = list;
    return list;
  };

  const renderCompareChips = (compareList) => {
    if (!els.dialogCompareChips) return;
    if (!compareList.length) {
      els.dialogCompareChips.hidden = true;
      els.dialogCompareChips.innerHTML = "";
      return;
    }
    els.dialogCompareChips.hidden = false;
    els.dialogCompareChips.innerHTML = compareList
      .map(
        (cmp, idx) =>
          `<button type="button" class="chip-btn compare-chip cmp-slot-${idx}" data-cmp-uid="${escapeHtml(cmp.uid)}" aria-label="Remove ${escapeHtml(playerName(cmp))} from comparison">
            <span class="cmp-dot" aria-hidden="true"></span>
            <span>${escapeHtml(playerName(cmp))}</span>
            <span class="chip-x" aria-hidden="true">×</span>
          </button>`
      )
      .join("");
    els.dialogCompareChips.querySelectorAll(".compare-chip").forEach((btn) => {
      btn.addEventListener("click", () => {
        const uid = btn.dataset.cmpUid;
        if (els.dialogCompareSelect.value === uid) {
          extraCompareList = extraCompareList.filter((e) => e.uid !== uid);
          const nextPrimary = extraCompareList.shift() || null;
          els.dialogCompareSelect.value = nextPrimary?.uid || "";
        } else {
          extraCompareList = extraCompareList.filter((e) => e.uid !== uid);
        }
        rebuildCompareOptions(els.dialogCompareSearch?.value || "");
        drawCompare();
      });
    });
  };

  const compareInitials = (cmp) => {
    const parts = playerName(cmp).trim().split(/\s+/).filter(Boolean);
    if (parts.length >= 2) return `${parts[0][0]}${parts[parts.length - 1][0]}`.toUpperCase();
    return (parts[0] || "?").slice(0, 2).toUpperCase();
  };

  const renderMetricRows = (compareList) => {
    const cmps = Array.isArray(compareList) ? compareList : [];
    const activeCfg = getActiveScoreConfig(dataset);
    const activeMeta = getActiveScoreMeta(dataset);
    const cfgByKey = new Map((activeCfg?.metrics || []).map((item) => [item.key, item]));
    const metricsHeading = els.dialogProfileMetrics?.querySelector("h3");
    if (metricsHeading) {
      const scaleText =
        activeMeta?.method === "zscore"
          ? "Z-Scores"
          : activeMeta?.method === "minmax"
            ? "Min-Max Scores"
            : "Percentiles";
      metricsHeading.textContent = `Per-90 Output & ${scaleText}`;
    }
    if (els.dialogCompareLegend) {
      if (cmps.length) {
        els.dialogCompareLegend.textContent = `vs ${cmps.map((c) => playerName(c)).join(", ")}`;
        els.dialogCompareLegend.hidden = false;
      } else {
        els.dialogCompareLegend.hidden = true;
      }
    }
    els.dialogStatsList.innerHTML = displayMetrics
      .map((m) => {
        const formatted = formatStat(m.key, player[m.key]);
        const pct = getPlayerMetricPct(player, m.key, dataset, baseline);
        const valueUnavailable = formatted === "—";
        const hasPct = !valueUnavailable && pct !== null && pct !== undefined;
        const pctHtml = hasPct
          ? `<span class="pct-pill ${pctClass(pct)}">${pct}</span>`
          : `<span class="pct-pill pct-mid is-unavailable" title="${valueUnavailable ? "Unavailable" : "Percentile unavailable"}">n/a</span>`;
        const higherIsBetter = cfgByKey.get(m.key)?.higher_is_better ?? m.higher_is_better;
        const dirCue =
          higherIsBetter === false
            ? ` <span class="subtitle" title="Lower values are better">↓</span>`
            : "";
        const metricTip = getMetricDescription({ ...m, higher_is_better: higherIsBetter });
        const cmpHtml = cmps
          .map((cmp, idx) => {
            const cFormatted = formatStat(m.key, cmp[m.key]);
            const cmpPct = getPlayerMetricPct(cmp, m.key, dataset, baseline);
            const cValueUnavailable = cFormatted === "—";
            const cHasPct = !cValueUnavailable && cmpPct !== null && cmpPct !== undefined;
            const cPill = cHasPct
              ? ` <span class="pct-pill ${pctClass(cmpPct)}">${cmpPct}</span>`
              : ` <span class="pct-pill pct-mid is-unavailable" title="${cValueUnavailable ? "Unavailable" : "Percentile unavailable"}">n/a</span>`;
            const tag = compareInitials(cmp);
            return `<span class="stat-cmp-val cmp-slot-${idx}" title="${escapeHtml(playerName(cmp))}">${escapeHtml(tag)}: ${cFormatted}${cPill}</span>`;
          })
          .join("");
        return `
          <div class="stat-row">
            <span title="${escapeHtml(metricTip)}">${escapeHtml(m.label)}${dirCue}</span>
            <div class="stat-vals">
              <strong>${formatted}</strong>
              ${pctHtml}
              ${cmpHtml}
            </div>
            <div class="stat-bar-wrap${valueUnavailable ? " is-unavailable" : ""}"${valueUnavailable ? ' title="Unavailable"' : ""}>${
              hasPct ? `<div class="stat-bar-fill ${pctClass(pct)}" style="width:${pct}%"></div>` : ""
            }</div>
          </div>
        `;
      })
      .join("");
  };

  const cmpClubLabel = (cmp) =>
    cmp?.is_hull && season === state.season ? state.meta?.club_short_name || "Club" : clubNameOf(cmp);

  const syncCompareAddButton = (activeCmps) => {
    if (!compareAddBtn) return;
    const curUid = els.dialogCompareSelect?.value;
    const canKeepAndAdd = Boolean(curUid) && activeCmps.length < 3;
    compareAddBtn.disabled = !canKeepAndAdd;
    compareAddBtn.title =
      activeCmps.length >= 3
        ? "Maximum 3 comparison players selected"
        : curUid
          ? "Keep current player in comparison and pick another (max 3)"
          : "Select a player first to add to comparison";
  };

  const drawCompare = (refreshProgression = true) => {
    const activeCmps = getActiveCompares();
    syncCompareAddButton(activeCmps);
    renderCompareChips(activeCmps);
    renderRadar(player, activeCmps, dataset, baseline, cmpClubLabel);
    renderMetricRows(activeCmps);
    if (refreshProgression && !els.progressionChart.hidden) {
      renderPlayerProgression(player, dataset.position, season, openToken, loadPositionFn, activeCmps);
    }
  };
  els.dialogCompareSelect.onchange = () => {
    const curUid = els.dialogCompareSelect.value;
    if (curUid) extraCompareList = extraCompareList.filter((e) => e.uid !== curUid);
    rebuildCompareOptions(els.dialogCompareSearch?.value || "");
    drawCompare();
  };
  if (compareAddBtn) {
    compareAddBtn.onclick = () => {
      const curUid = els.dialogCompareSelect.value;
      const curObj = curUid ? playerByUid.get(curUid) : null;
      if (!curObj) return;
      const active = getSelectedCompareObjects();
      if (active.length >= 3) return;
      if (!extraCompareList.some((e) => e.uid === curObj.uid)) {
        extraCompareList = [...extraCompareList, curObj].slice(0, 2);
      }
      els.dialogCompareSelect.value = "";
      rebuildCompareOptions(els.dialogCompareSearch?.value || "");
      drawCompare();
      els.dialogCompareSelect.focus();
    };
  }
  if (els.dialogCompareSearch) {
    els.dialogCompareSearch.oninput = () => {
      rebuildCompareOptions(els.dialogCompareSearch.value);
    };
    els.dialogCompareSearch.onkeydown = (ev) => {
      if (ev.key === "Enter") {
        const matches = rebuildCompareOptions(els.dialogCompareSearch.value);
        if (matches.length) {
          ev.preventDefault();
          els.dialogCompareSelect.value = matches[0].uid;
          extraCompareList = extraCompareList.filter((e) => e.uid !== matches[0].uid);
          els.dialogCompareSearch.value = "";
          if (els.dialogCompareSearchStatus) els.dialogCompareSearchStatus.hidden = true;
          if (compareResultsEl) compareResultsEl.hidden = true;
          rebuildCompareOptions("");
          drawCompare();
        }
      }
    };
  }
  if (compareResultsEl) {
    compareResultsEl.onclick = (ev) => {
      const addBtn = ev.target.closest(".compare-add-btn[data-cmp-add-uid]");
      if (addBtn) {
        const addUid = addBtn.dataset.cmpAddUid;
        const added = playerByUid.get(addUid);
        if (!added) return;
        const current = getSelectedCompareObjects();
        if (current.length >= 3 || current.some((c) => c.uid === addUid)) return;
        if (!els.dialogCompareSelect.value) {
          els.dialogCompareSelect.value = addUid;
        } else {
          extraCompareList = [...extraCompareList.filter((e) => e.uid !== addUid), added].slice(0, 2);
        }
        rebuildCompareOptions(els.dialogCompareSearch?.value || "");
        drawCompare();
        return;
      }
      const btn = ev.target.closest(".compare-match-btn[data-cmp-uid]");
      if (!btn) return;
      const uid = btn.dataset.cmpUid;
      extraCompareList = extraCompareList.filter((e) => e.uid !== uid);
      els.dialogCompareSelect.value = uid;
      if (els.dialogCompareSearch) els.dialogCompareSearch.value = "";
      if (els.dialogCompareSearchStatus) els.dialogCompareSearchStatus.hidden = true;
      compareResultsEl.hidden = true;
      rebuildCompareOptions("");
      drawCompare();
    };
  }

  renderMetricRows([]);
  resetProgressionUi(options?.preserveProgressionMetric);
  showPlayerModal(dialogBody, options?.preserveScroll);

  requestAnimationFrame(() => {
    if (!els.playerDialog.open || state.dialogOpenToken !== openToken) return;
    drawCompare(false);
    if (deferredProgressionTimer) clearTimeout(deferredProgressionTimer);
    // Defer multi-season progression fetches past initial dialog paint so large JSON parses do not block modal open.
    deferredProgressionTimer = setTimeout(() => {
      deferredProgressionTimer = null;
      if (!els.playerDialog.open || state.dialogOpenToken !== openToken) return;
      renderPlayerProgression(player, dataset.position, season, openToken, loadPositionFn, state.activeComparePlayers);
    }, 0);
  });
}

export function toggleRowShortlist(player, position = state.pos, season = state.season) {
  const uid = player.uid;
  const name = playerName(player);
  if (state.shortlist[uid]) {
    const prevEntry = state.shortlist[uid];
    const hadCompare = state.shortlistCompareUids.has(uid);
    delete state.shortlist[uid];
    state.shortlistCompareUids.delete(uid);
    saveShortlist();
    window.dispatchEvent(new Event("moneyball:shortlist-changed"));
    showToast(`Removed ${name} from shortlist`, {
      actionLabel: "Undo",
      onAction: () => {
        state.shortlist[uid] = prevEntry;
        if (hadCompare) state.shortlistCompareUids.add(uid);
        saveShortlist();
        window.dispatchEvent(new Event("moneyball:shortlist-changed"));
        if (state.tabulatorTable?.getData?.()?.some((r) => r.uid === uid)) {
          state.tabulatorTable.getRow(uid)?.reformat?.();
        }
        if (els.shortlistDialog?.open) renderShortlist();
        if (els.playerDialog?.open && state.activeProfile?.player?.uid === uid && els.dialogShortlistBtn) {
          els.dialogShortlistBtn.textContent = "Remove from Shortlist";
        }
      },
    });
    return false;
  }
  state.shortlist[uid] = {
    uid,
    name: player.name ?? "",
    img_id: player.img_id ?? "",
    club_uid: player.club_uid ?? "",
    club_img_id: player.club_img_id ?? "",
    club: clubNameOf(player),
    league: player.league ?? "",
    nation: player.nation ?? "",
    foot: player.foot ?? "",
    age: player.age,
    positions: player.positions,
    minutes: player.minutes,
    avg_rating: player.avg_rating,
    active_score: player.active_score,
    value: player.value,
    value_state: player.value_state,
    wage: player.wage,
    contract_end: player.contract_end,
    pos_group: position,
    season,
    note: "",
    added_at: Date.now(),
    ...(position ? {} : { profile: player }),
  };
  saveShortlist();
  window.dispatchEvent(new Event("moneyball:shortlist-changed"));
  showToast(`Added ${name} to shortlist`);
  return true;
}

function enrichShortlistEntry(entry) {
  const filteredMatch = state.filtered?.find((r) => r.uid === entry.uid);
  const cachedDs = entry.pos_group ? state.cache.get(`${state.season || "latest"}:${entry.pos_group}`) : null;
  const cachedMatch = filteredMatch || cachedDs?.players?.find((p) => p.uid === entry.uid);
  if (!cachedMatch) return { ...entry, score_label: "Saved Score" };
  const hasFilteredScore = Boolean(filteredMatch);
  const roleLabel = hasFilteredScore
    ? els.role?.selectedOptions?.[0]?.textContent?.trim() || "Role Score"
    : "Overall Score";
  return {
    ...entry,
    img_id: cachedMatch.img_id ?? entry.img_id,
    club_uid: cachedMatch.club_uid ?? entry.club_uid,
    club_img_id: cachedMatch.club_img_id ?? entry.club_img_id,
    club: clubNameOf(cachedMatch),
    league: cachedMatch.league ?? entry.league,
    age: cachedMatch.age ?? entry.age,
    minutes: cachedMatch.minutes ?? entry.minutes,
    avg_rating: cachedMatch.avg_rating ?? entry.avg_rating,
    active_score: filteredMatch ? filteredMatch.active_score : (cachedMatch.score_overall ?? entry.active_score),
    score_label: roleLabel,
    value: cachedMatch.value ?? entry.value,
    value_state: cachedMatch.value_state ?? entry.value_state,
    wage: cachedMatch.wage ?? entry.wage,
    contract_end: cachedMatch.contract_end ?? entry.contract_end,
  };
}

export function filteredShortlist() {
  const position = els.shortlistPosition.value;
  const sortBy = els.shortlistSort?.value || "added";
  const query = normalizeSearchText(els.shortlistSearch?.value);
  const saved = Object.values(state.shortlist).map(enrichShortlistEntry);
  const list = saved.filter((player) => {
    if (position) {
      const matchesGroup = player.pos_group ? player.pos_group === position : false;
      const matchesToken = !player.pos_group && parsePlayerPositions(player.positions).includes(position);
      if (!matchesGroup && !matchesToken) return false;
    }
    if (query) {
      const hay = normalizeSearchText(`${player.name ?? ""} ${player.club ?? ""} ${player.league ?? ""} ${player.note ?? ""}`);
      if (!hay.includes(query)) return false;
    }
    return true;
  });
  if (sortBy === "score") {
    list.sort((a, b) => {
      const sa = a.active_score != null && Number.isFinite(Number(a.active_score)) ? Number(a.active_score) : -Infinity;
      const sb = b.active_score != null && Number.isFinite(Number(b.active_score)) ? Number(b.active_score) : -Infinity;
      return sb - sa || collator.compare(playerName(a), playerName(b));
    });
  } else if (sortBy === "value") {
    list.sort((a, b) => {
      const av = Number.isFinite(Number(a.value)) && a.value != null ? Number(a.value) : Infinity;
      const bv = Number.isFinite(Number(b.value)) && b.value != null ? Number(b.value) : Infinity;
      return av - bv || collator.compare(playerName(a), playerName(b));
    });
  } else if (sortBy === "age") {
    list.sort((a, b) => {
      const aa = a.age != null && Number.isFinite(Number(a.age)) ? Number(a.age) : Infinity;
      const ba = b.age != null && Number.isFinite(Number(b.age)) ? Number(b.age) : Infinity;
      return aa - ba || collator.compare(playerName(a), playerName(b));
    });
  } else if (sortBy === "name") {
    list.sort((a, b) => collator.compare(playerName(a), playerName(b)));
  } else {
    list.sort((a, b) => (Number(b.added_at) || 0) - (Number(a.added_at) || 0));
  }
  return list;
}

export function updateShortlistCompareButton() {
  const cnt = state.shortlistCompareUids.size;
  if (els.btnShortlistCompare) {
    els.btnShortlistCompare.textContent = `Compare Selected (${cnt})`;
    els.btnShortlistCompare.hidden = cnt < 2;
  }
  if (els.btnShortlistClearCompare) {
    els.btnShortlistClearCompare.hidden = cnt < 1;
  }
  if (els.shortlistCompareHint) {
    const firstUid = [...state.shortlistCompareUids][0];
    const lockedPos = firstUid ? state.shortlist[firstUid]?.pos_group : "";
    if (cnt >= 1 && lockedPos) {
      els.shortlistCompareHint.textContent = `Comparing ${lockedPos} players (${cnt}/4 selected). Other positions disabled.`;
      els.shortlistCompareHint.hidden = false;
    } else {
      els.shortlistCompareHint.hidden = true;
    }
  }
}

export async function refreshShortlistDatasets(loadPositionFn) {
  if (!loadPositionFn) return;
  const groups = [...new Set(Object.values(state.shortlist).map((p) => p.pos_group).filter(Boolean))];
  let loadedAny = false;
  await Promise.all(
    groups.map(async (grp) => {
      const key = `${state.season || "latest"}:${grp}`;
      if (state.cache.has(key)) return;
      try {
        await loadPositionFn(grp, state.season);
        loadedAny = true;
      } catch {
        // Ignore unavailable position dataset
      }
    })
  );
  if (loadedAny && els.shortlistDialog?.open) renderShortlist();
}

export function renderShortlist() {
  const saved = Object.values(state.shortlist);
  const posGroups = [
    ...new Set(
      saved.flatMap((player) =>
        player.pos_group ? [player.pos_group] : parsePlayerPositions(player.positions)
      )
    ),
  ].sort(collator.compare);
  const selected = els.shortlistPosition.value;
  els.shortlistPosition.replaceChildren(
    new Option("All Position Groups", ""),
    ...posGroups.map((grp) => new Option(POS_LABELS[grp] ? `${grp} — ${POS_LABELS[grp]}` : grp, grp))
  );
  els.shortlistPosition.value = posGroups.includes(selected) ? selected : "";
  els.shortlistPosition.disabled = !posGroups.length;

  const items = filteredShortlist();
  els.btnExportShortlist.disabled = !items.length;
  els.btnClearShortlist.disabled = !saved.length;
  updateShortlistCompareButton();

  const firstCmpUid = [...state.shortlistCompareUids][0];
  const lockedPos = firstCmpUid ? state.shortlist[firstCmpUid]?.pos_group || "" : "";

  els.shortlistBody.innerHTML = items.length
    ? items
        .map((player) => {
          const scorePill =
            player.active_score != null && Number.isFinite(Number(player.active_score))
              ? `<span class="pct-pill ${pctClass(Math.round(Number(player.active_score)))}" title="${escapeHtml(player.score_label || "Role Score")}">${Number(player.active_score).toFixed(1)}</span>`
              : `<span class="pct-pill pct-mid is-unavailable" title="Score unavailable">—</span>`;
          const isCmp = state.shortlistCompareUids.has(player.uid);
          const posMismatch = Boolean(lockedPos && !isCmp && player.pos_group !== lockedPos);
          const cmpDisabled = !player.pos_group || posMismatch;
          const cmpTitle = !player.pos_group
            ? "No scouting stats available for comparison"
            : posMismatch
              ? `Only ${lockedPos} players can be compared together`
              : "Select to compare";
          const posTag = player.pos_group ? `<span class="score-default-tag">${escapeHtml(player.pos_group)}</span>` : "";
          const seasonTag =
            player.season && state.season && player.season !== state.season
              ? `<span class="score-default-tag" title="Saved from season ${escapeHtml(player.season)}">${escapeHtml(player.season)}</span>`
              : "";
          return `
    <div class="shortlist-item" data-uid="${escapeHtml(player.uid)}">
      <div class="shortlist-item-check">
        <input type="checkbox" class="shortlist-compare-cb" data-uid="${escapeHtml(player.uid)}" ${
            isCmp ? "checked" : ""
          } ${cmpDisabled ? "disabled" : ""} title="${escapeHtml(cmpTitle)}" aria-label="Select ${escapeHtml(playerName(player))} to compare">
        <img class="tab-avatar" src="${personImgUrl(player)}" alt="" width="34" height="34" loading="lazy" decoding="async">
      </div>
      <div class="shortlist-item-main">
        <div class="shortlist-item-title">
          <button type="button" class="player-link" data-action="profile">${escapeHtml(playerName(player))}</button>
          ${scorePill}
          ${posTag}
          ${seasonTag}
          <img class="tab-crest" src="${clubImgUrl(player.club_img_id || player.club_uid, clubNameOf(player))}" alt="" width="16" height="16" loading="lazy" decoding="async">
          <span>${escapeHtml(clubNameOf(player))} · Age ${escapeHtml(player.age ?? "?")} · ${escapeHtml(parsePlayerPositions(player.positions).join(", ") || "—")}</span>
        </div>
        <div class="subtitle">Mins ${escapeHtml(player.minutes ?? "—")} · Value ${escapeHtml(formatPlayerValue(player))} · Wage ${
            player.wage == null ? "—" : `${formatMoney(player.wage)}/wk`
          } · Contract ${escapeHtml(player.contract_end || "—")}</div>
        <div class="shortlist-note-row">
          <input type="text" class="shortlist-note-input" data-action="note" placeholder="Add scout note..." aria-label="Scout note for ${escapeHtml(playerName(player))}" value="${escapeHtml(player.note || "")}">
          <span class="shortlist-note-saved subtitle" aria-live="polite" hidden>Saved</span>
        </div>
      </div>
      <div class="dialog-head-actions">
        <button type="button" class="btn secondary" data-action="copy-name" ${player.name ? "" : "disabled"}>Copy Name</button>
        <button type="button" class="btn secondary remove-shortlist-btn" data-action="remove">Remove</button>
      </div>
    </div>
  `;
        })
        .join("")
    : `<p class="subtitle">${
        saved.length
          ? "No shortlisted players match your search or position filter."
          : "No players shortlisted yet. Select the star next to a player to add them."
      }</p>`;
}

export async function openShortlistedPlayer(saved, button, loadPositionFn, options = {}) {
  if (saved.profile) {
    openPlayerDialog(saved.profile, null, saved.season, loadPositionFn, options);
    return;
  }
  if (button) button.disabled = true;
  const seasons = new Set([state.season, saved.season ?? state.season, ...state.seasons.map((entry) => entry.season)]);
  try {
    for (const season of seasons) {
      const dataset = await loadPositionFn(saved.pos_group, season).catch(() => null);
      if (button && (!els.shortlistDialog.open || !button.isConnected || els.playerDialog.open)) return;
      const player = dataset?.players.find((row) => row.uid === saved.uid);
      if (player) {
        if (button) button.disabled = false;
        openPlayerDialog(player, dataset, season, loadPositionFn, options);
        return;
      }
    }
    showToast("Player unavailable in the saved archive");
  } finally {
    if (button) button.disabled = false;
  }
}
