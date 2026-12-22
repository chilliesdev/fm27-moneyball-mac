export const POS_LABELS = {
  ST: "Strikers",
  W: "Wingers / Wide",
  AM: "Attacking Midfielders",
  CM: "Central Midfielders",
  DM: "Defensive Midfielders",
  FB_WB: "Full-Backs / Wing-Backs",
  CB: "Centre-Backs",
  GK: "Goalkeepers",
};

export const DEFAULT_AXES = {
  ST: ["npxg_p90", "xa_p90"],
  W: ["npxg_p90", "xa_p90"],
  AM: ["npxg_p90", "xa_p90"],
  CM: ["prog_passes_p90", "tackles_cmp_p90"],
  DM: ["prog_passes_p90", "tackles_cmp_p90"],
  FB_WB: ["xa_p90", "tackles_cmp_p90"],
  CB: ["headers_won_pct", "prog_passes_p90"],
  GK: ["xg_prevented_p90", "save_pct"],
};

export const SCATTER_PRESETS = {
  ST: [
    { label: "Threat vs Creation", x: "npxg_p90", y: "xa_p90" },
    { label: "Shot Quality vs Volume", x: "shots_p90", y: "xg_per_shot" },
    { label: "Finishing vs xG", x: "npxg_p90", y: "goals_p90" },
    { label: "Link Play vs Aerials", x: "op_key_passes_p90", y: "headers_won_p90" },
    { label: "Finishing Overperformance", x: "npxg_p90", y: "npg_minus_npxg_p90" },
    { label: "Expected Threat vs Value", x: "npxg_xa_p90", y: "value_efficiency" },
  ],
  W: [
    { label: "Threat vs Creation", x: "npxg_p90", y: "xa_p90" },
    { label: "Dribbling vs Crossing", x: "dribbles_p90", y: "op_crosses_cmp_p90" },
    { label: "Progression vs Chances", x: "prog_passes_p90", y: "ccc_p90" },
    { label: "Assist Luck (xA vs A-xA)", x: "xa_p90", y: "a_minus_xa_p90" },
    { label: "Threat vs Value Efficiency", x: "npxg_xa_p90", y: "value_efficiency" },
  ],
  AM: [
    { label: "Threat vs Creation", x: "npxg_p90", y: "xa_p90" },
    { label: "Key Passes vs Dribbles", x: "op_key_passes_p90", y: "dribbles_p90" },
    { label: "Progression vs Shots", x: "prog_passes_p90", y: "shots_p90" },
    { label: "Chance Quality (KP vs xA/KP)", x: "key_passes_p90", y: "xa_per_key_pass" },
  ],
  CM: [
    { label: "Progression vs Tackles", x: "prog_passes_p90", y: "tackles_cmp_p90" },
    { label: "Creativity vs Ball Retention", x: "xa_p90", y: "pass_pct" },
    { label: "Ball Winning vs Workrate", x: "poss_won_p90", y: "distance_p90" },
    { label: "PAdj Defending vs Prog Share", x: "padj_def_actions_p90", y: "prog_pass_pct" },
  ],
  DM: [
    { label: "Progression vs Tackles", x: "prog_passes_p90", y: "tackles_cmp_p90" },
    { label: "Interceptions vs Tackle %", x: "interceptions_p90", y: "tackle_pct" },
    { label: "Passing Volume vs Accuracy", x: "passes_cmp_p90", y: "pass_pct" },
    { label: "PAdj Tackles vs PAdj Interceptions", x: "padj_tackles_p90", y: "padj_interceptions_p90" },
  ],
  FB_WB: [
    { label: "Creation vs Tackles", x: "xa_p90", y: "tackles_cmp_p90" },
    { label: "Open-Play Crosses vs Dribbles", x: "op_crosses_cmp_p90", y: "dribbles_p90" },
    { label: "Progression vs Interceptions", x: "prog_passes_p90", y: "interceptions_p90" },
    { label: "PAdj Defending vs xA", x: "padj_def_actions_p90", y: "xa_p90" },
  ],
  CB: [
    { label: "Aerial % vs Progression", x: "headers_won_pct", y: "prog_passes_p90" },
    { label: "Headers Won vs Interceptions", x: "headers_won_p90", y: "interceptions_p90" },
    { label: "Passing Accuracy vs Volume", x: "passes_cmp_p90", y: "pass_pct" },
    { label: "PAdj Defending vs Prog Share", x: "padj_def_actions_p90", y: "prog_pass_pct" },
  ],
  GK: [
    { label: "xG Prevented vs Save %", x: "xg_prevented_p90", y: "save_pct" },
    { label: "Shots Faced vs Goals Allowed", x: "sot_faced_p90", y: "goals_allowed_p90" },
    { label: "Clean Sheet % vs Pass %", x: "clean_sheet_pct", y: "pass_pct" },
    { label: "xG Prev / SoT vs Catch %", x: "xg_prev_per_sot", y: "gk_catch_pct" },
  ],
};

export const POSITION_TOKENS = [
  "ST", "AML", "AMR", "AMC", "ML", "MR", "MC", "DM", "DC", "DL", "DR", "WBL", "WBR", "GK",
];
export const FOOT_OPTIONS = ["Left", "Right", "Both"];
export const STATUS_OPTIONS = [
  "Expiring Soon",
  "On Loan",
  "Not On Loan",
  "Free Agent",
  "Bargain Clause",
  "Release Clause",
  "Active Clause Trigger",
  "HG Nation",
  "HG Club",
  "Low Injury Risk",
  "High Injury Risk",
  "Continental Exp",
];
export const CLUB_PAGE_SIZE = 250;
export const SQUAD_PAGE_SIZE = 24;
export const RADAR_MAX_AXES = 12;

export const MIN_FILTERS = [
  { id: "minAge", label: "Min Age", field: "age", prefix: "", suffix: "" },
  { id: "minVal", label: "Min Transfer Value", field: "value", prefix: "£", suffix: "" },
  { id: "minWage", label: "Min Weekly Wage", field: "wage", prefix: "£", suffix: "/wk" },
];

export const DEFAULT_FILTERS = {
  minMins: "900",
  minAge: "",
  maxAge: "25",
  minVal: "",
  maxVal: "15000000",
  minWage: "",
  maxWage: "999999999",
  contract: "all",
  maxClause: "",
  maxInjuries: "",
  minRep: "5500",
  dynamicPct: true,
  agePeerPct: false,
  shrinkRates: false,
  includeHull: true,
};

export const PROGRESSION_AXES = {
  ST: ["npxg_p90", "xa_p90"],
  W: ["npxg_p90", "xa_p90"],
  AM: ["npxg_p90", "xa_p90"],
  CM: ["prog_passes_p90", "tackles_cmp_p90"],
  DM: ["prog_passes_p90", "tackles_cmp_p90"],
  FB_WB: ["xa_p90", "tackles_cmp_p90"],
  CB: ["headers_won_p90", "prog_passes_p90"],
  GK: ["xg_prevented_p90", "goals_allowed_p90"],
};

export const SHORTLIST_KEY = "fm27_moneyball_shortlist_v1";
export const LEGACY_SHORTLIST_KEY = "hull_fm27_moneyball_shortlist_v1";
export const PRESETS_KEY = "fm27_moneyball_role_presets_v1";
export const COLS_KEY = "fm27_moneyball_cols_v1";
export const SAVED_VIEWS_KEY = "fm27_moneyball_saved_views_v1";
export const LAST_VIEW_KEY = "fm27_moneyball_last_view_v1";
export const UI_PREFS_KEY = "fm27_moneyball_ui_prefs_v1";

export const METHOD_LABELS = {
  percentile: "Percentile",
  zscore: "Z-Score",
  minmax: "Min-Max",
};

export const METHOD_HINTS = {
  percentile: "Rank-based (0–100): compares players by rank in the baseline pool. Robust to extreme outliers.",
  zscore: "Distance from average (0–100, 50 = pool mean, ±3σ): rewards standout outliers more strongly.",
  minmax: "Linear scale from pool min (0) to max (100): preserves raw gaps, sensitive to single extreme outliers.",
};

export const METRIC_DESCRIPTIONS = {
  xa: "Expected assists. Estimates how many goals the chances created by the player are worth.",
  xg: "Expected goals. Add the chance of scoring from each shot, including penalties.",
  score: "Moneyball score out of 100. It combines the available stat scores for this role using their weights. Missing stats do not count.",
  minutes: "Total time on the pitch. A short playing time makes per-90 rates less reliable.",
  apps: "Matches played, including starts and substitute appearances.",
  starts: "Matches in which the player was in the starting eleven.",
  goals: "Total goals scored, including penalties.",
  assists: "Total passes or touches credited with setting up a goal.",
  penalty_pct: "Penalties scored divided by penalties taken, multiplied by 100. No attempts means no percentage.",
  penalties_taken_p90: "Penalty kicks attempted per 90 minutes.",
  penalties_scored_p90: "Goals from penalty kicks per 90 minutes.",
  free_kick_shots_p90: "Shots from free kicks per 90 minutes.",
  value: "Estimated transfer value in pounds.",
  wage: "Weekly pay in pounds.",
  age: "Player age in years.",
  positionRank: "Rank by Moneyball score among scored players in this position and league group. Ties share a rank. An estimated rank includes the player as a new entrant.",
  avg_rating: "Mean FM match rating out of 10 across rated appearances.",
  potm_p90: "Player of the Match awards per 90 minutes.",
  goals_p90: "Total goals scored per 90 minutes.",
  npxg_p90: "Non-penalty Expected Goals per 90 minutes (shot quality excluding penalties).",
  xg_p90: "Expected goals per 90 minutes. Adds the scoring probability of each shot, including penalties. A higher value means more or better chances.",
  shots_p90: "Total shots attempted per 90 minutes.",
  sot_p90: "Shots on target per 90 minutes.",
  sot_pct: "Percentage of shots that hit the target.",
  conversion_pct: "Percentage of total shots converted into goals.",
  xg_per_shot: "Average Expected Goals per shot (measures shot quality).",
  shots_outside_box_p90: "Shots taken from outside the penalty area per 90 minutes.",
  dribbles_p90: "Completed dribbles per 90 minutes.",
  offsides_p90: "Offsides committed per 90 minutes (lower is better).",
  fouls_against_p90: "Fouls won per 90 minutes.",
  assists_p90: "Assists recorded per 90 minutes.",
  xa_p90: "Expected assists per 90 minutes. Estimates how many goals the chances a player creates are worth, regardless of the actual finish.",
  key_passes_p90: "Total passes leading directly to a shot (including set pieces) per 90 minutes.",
  op_key_passes_p90: "Open-play passes leading directly to a shot per 90 minutes.",
  ccc_p90: "Clear-cut (high-value) scoring chances created per 90 minutes.",
  passes_att_p90: "Passes attempted per 90 minutes.",
  passes_cmp_p90: "Passes completed per 90 minutes.",
  pass_pct: "Percentage of attempted passes completed.",
  prog_passes_p90: "Progressive passes moving the ball significantly toward goal per 90 minutes.",
  crosses_att_p90: "Total crosses attempted per 90 minutes.",
  crosses_cmp_p90: "Total crosses completed per 90 minutes.",
  cross_pct: "Percentage of attempted crosses completed.",
  op_crosses_att_p90: "Open-play crosses attempted per 90 minutes.",
  op_crosses_cmp_p90: "Open-play crosses completed per 90 minutes.",
  op_cross_pct: "Percentage of open-play crosses completed.",
  tackles_att_p90: "Tackles attempted per 90 minutes.",
  tackles_cmp_p90: "Tackles won/completed per 90 minutes.",
  tackle_pct: "Percentage of attempted tackles won.",
  key_tackles_p90: "Crucial last-ditch/goal-saving tackles per 90 minutes.",
  interceptions_p90: "Passes intercepted per 90 minutes.",
  poss_won_p90: "Possession recoveries won per 90 minutes.",
  poss_lost_p90: "Possession turnovers lost per 90 minutes (lower is better).",
  pressures_att_p90: "Pressing actions attempted per 90 minutes.",
  pressures_cmp_p90: "Successful pressing actions completed per 90 minutes.",
  blocks_p90: "Passes and crosses blocked per 90 minutes.",
  shots_blocked_p90: "Shots blocked per 90 minutes.",
  clearances_p90: "Defensive clearances per 90 minutes.",
  aerial_att_p90: "Aerial duels attempted per 90 minutes.",
  headers_won_p90: "Aerial headers won per 90 minutes.",
  headers_lost_p90: "Aerial headers lost per 90 minutes (lower is better).",
  headers_won_pct: "Percentage of aerial duels won.",
  key_headers_p90: "Crucial defensive/attacking headers per 90 minutes.",
  fouls_made_p90: "Fouls conceded per 90 minutes (lower is better).",
  yellow_cards_p90: "Yellow cards received per 90 minutes (lower is better).",
  red_cards_p90: "Red cards received per 90 minutes (lower is better).",
  mistakes_p90: "Errors leading directly to a goal per 90 minutes (lower is better).",
  distance_p90: "Total distance covered (km) per 90 minutes.",
  sprints_p90: "High-intensity sprints per 90 minutes.",
  xg_prevented_p90: "Expected Goals prevented above average shot-stopping per 90 minutes.",
  save_pct: "Percentage of shots on target faced that were saved.",
  saves_p90: "Total saves made per 90 minutes.",
  saves_held_p90: "Saves caught cleanly per 90 minutes.",
  saves_parried_p90: "Saves parried per 90 minutes.",
  saves_tipped_p90: "Saves tipped away per 90 minutes.",
  sot_faced_p90: "Shots on target faced per 90. Update the archive if the live goalkeeper totals have changed.",
  goals_allowed_p90: "Goals conceded per 90 minutes (lower is better).",
  clean_sheet_pct: "Percentage of appearances ending in a clean sheet.",
  start_pct: "Percentage of appearances started (flags regular starters vs impact substitutes).",
  mins_per_app: "Average minutes played per appearance.",
  avail_mins_pct: "Share of club's played league minutes completed by this player.",
  career_seasons: "Senior league seasons with 450+ minutes recorded in save history.",
  yoy_rating_delta: "Change in average league rating compared to previous 450+ minute season.",
  npxg_xa_p90: "Expected goals from non-penalty shots plus expected assists per 90 minutes. Measures scoring and creation together.",
  adj_npxg_xa_p90: "Non-penalty xG plus xA per 90, blended with 450 minutes at the position average. Short samples move more towards that average.",
  yoy_npxg_xa_delta: "Change in np-xG + xA per 90 compared to previous 450+ minute season.",
  npg_minus_npxg_p90: "Non-penalty goals minus non-penalty xG per 90 (finishing overperformance).",
  npxg_per_shot: "Non-penalty Expected Goals per non-penalty shot (open-play shot quality).",
  box_shot_pct: "Percentage of shots taken from inside the penalty area.",
  team_goal_share_pct: "Player’s share of squad goals in the selected competition. Dated archives use league goals.",
  team_xg_share_pct: "Player's percentage share of club squad non-penalty xG.",
  a_minus_xa_p90: "Assists minus Expected Assists per 90 (negative values can flag creators held back by weak finishing).",
  xa_per_key_pass: "Average Expected Assists per key pass (measures chance quality created).",
  op_key_pass_pct: "Share of key passes coming from open play (excludes set-piece inflation).",
  op_cross_share_pct: "Share of attempted crosses coming from open play.",
  prog_pass_pct: "Progressive passes as a percentage of completed passes (verticality).",
  team_xa_share_pct: "Player's percentage share of club squad Expected Assists.",
  net_poss_p90: "Possession recoveries won minus turnovers lost per 90 minutes.",
  poss_win_pct: "Possession won as a percentage of total possession won + lost events.",
  def_actions_p90: "Combined tackles won, interceptions, and blocks per 90 minutes.",
  adj_def_actions_p90: "Defensive actions per 90, blended with 450 minutes at the position average. Short samples move more towards that average.",
  padj_tackles_p90: "Possession-adjusted tackles won per 90 (scaled to 50% club possession baseline).",
  padj_interceptions_p90: "Possession-adjusted interceptions per 90 (scaled to 50% club possession baseline).",
  padj_def_actions_p90: "Possession-adjusted defensive actions per 90 (scaled to 50% club possession baseline).",
  pressure_pct: "Percentage of pressing actions completed successfully.",
  clean_tackle_pct: "Tackles won as a percentage of tackles won plus fouls conceded.",
  net_fouls_p90: "Fouls won minus fouls conceded per 90 minutes.",
  gk_catch_pct: "Percentage of total saves caught cleanly rather than parried or tipped.",
  xg_prev_per_sot: "Expected goals prevented per shot on target faced. Requires matched goalkeeper totals and at least one shot faced.",
  proj_league_score: "Estimated Moneyball score out of 100 in the target league. Uses the current role score, minutes, position, league strength and club strength. Short samples move closer to the average.",
  proj_league_delta: "Estimated score in the target league minus the current score. Positive values mean an increase in points.",
  proj_npxg_xa_p90: "Estimated non-penalty expected goals plus expected assists per 90 in the target league. The estimate accounts for position, minutes and changes in league and club strength.",
  proj_avg_rating: "Estimated average FM rating out of 10 in the target league. Uses match ratings, position, minutes and changes in league and club strength.",
  strength_adj_score: "Overall Score adjusted for league reputation tier around the loaded league median (~6,000) plus club strength and PPG context.",
  score_within_lg: "Overall Moneyball Score ranked strictly within the player's loaded domestic league.",
  value_efficiency: "Role Score residual above or below peers for transfer value, age, and league tier (higher = bigger bargain).",
  wage_efficiency: "Role Score residual above or below peers for weekly wage, age, and league tier (higher = better value).",
  age_peer_score: "Percentile rank of Overall Score among same-age peers in this position.",
  clause_discount_pct: "Percentage discount of active/minimum release clause below current transfer value.",
  club_est_poss_pct: "Estimated club possession % derived from squad pass share relative to league median.",
  club_ppg: "Club league points per game from current domestic standings.",
  league_avg_rep: "Trimmed-mean/median primary-club reputation for loaded domestic leagues (unavailable for unloaded leagues).",
  club_tenure_yrs: "Years at current club since join date.",
  injuries_total: "Total recorded career injuries in save history (lower is better).",
  injuries_major: "Moderate and major injuries recorded in save history (lower is better).",
  injuries_12m: "Injuries recorded in the last 12 months (lower is better).",
  injuries_match: "Career injuries suffered during matches (lower is better).",
  injuries_training: "Career injuries suffered during training (lower is better).",
  rating_std: "Match rating standard deviation from recent match logs (lower is more consistent).",
  big_game_rating: "Average match rating against high-reputation or top-6 opposition.",
  home_rating: "Average match rating in non-neutral home matches (requires 3+ home matches).",
  away_rating: "Average match rating in non-neutral away matches (requires 3+ away matches).",
  home_away_diff: "Away average rating minus home average rating (positive = strong away performer).",
  cont_minutes: "Continental competition minutes played this season.",
  cont_avg_rating: "Average match rating in continental competition this season.",
  cont_npxg_xa_p90: "Combined np-xG + xA per 90 in continental competition.",
  intl_minutes: "International minutes played this season.",
  intl_avg_rating: "Average match rating in international competition this season.",
};

export function getMetricDescription(meta) {
  if (!meta) return "";
  const base = METRIC_DESCRIPTIONS[meta.key] || meta.label || "";
  if (!base) return "";
  const dir = meta.higher_is_better === false ? "Lower is better" : "Higher is better";
  return base.includes("lower is better") ? base : `${base} (${dir})`;
}

export const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: "base" });
