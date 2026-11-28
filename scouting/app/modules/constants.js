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
  ],
  W: [
    { label: "Threat vs Creation", x: "npxg_p90", y: "xa_p90" },
    { label: "Dribbling vs Crossing", x: "dribbles_p90", y: "op_crosses_cmp_p90" },
    { label: "Progression vs Chances", x: "prog_passes_p90", y: "ccc_p90" },
  ],
  AM: [
    { label: "Threat vs Creation", x: "npxg_p90", y: "xa_p90" },
    { label: "Key Passes vs Dribbles", x: "op_key_passes_p90", y: "dribbles_p90" },
    { label: "Progression vs Shots", x: "prog_passes_p90", y: "shots_p90" },
  ],
  CM: [
    { label: "Progression vs Tackles", x: "prog_passes_p90", y: "tackles_cmp_p90" },
    { label: "Creativity vs Ball Retention", x: "xa_p90", y: "pass_pct" },
    { label: "Ball Winning vs Workrate", x: "poss_won_p90", y: "distance_p90" },
  ],
  DM: [
    { label: "Progression vs Tackles", x: "prog_passes_p90", y: "tackles_cmp_p90" },
    { label: "Interceptions vs Tackle %", x: "interceptions_p90", y: "tackle_pct" },
    { label: "Passing Volume vs Accuracy", x: "passes_cmp_p90", y: "pass_pct" },
  ],
  FB_WB: [
    { label: "Creation vs Tackles", x: "xa_p90", y: "tackles_cmp_p90" },
    { label: "Open-Play Crosses vs Dribbles", x: "op_crosses_cmp_p90", y: "dribbles_p90" },
    { label: "Progression vs Interceptions", x: "prog_passes_p90", y: "interceptions_p90" },
  ],
  CB: [
    { label: "Aerial % vs Progression", x: "headers_won_pct", y: "prog_passes_p90" },
    { label: "Headers Won vs Interceptions", x: "headers_won_p90", y: "interceptions_p90" },
    { label: "Passing Accuracy vs Volume", x: "passes_cmp_p90", y: "pass_pct" },
  ],
  GK: [
    { label: "xG Prevented vs Save %", x: "xg_prevented_p90", y: "save_pct" },
    { label: "Shots Faced vs Goals Allowed", x: "sot_faced_p90", y: "goals_allowed_p90" },
    { label: "Clean Sheet % vs Pass %", x: "clean_sheet_pct", y: "pass_pct" },
  ],
};

export const POSITION_TOKENS = [
  "ST", "AML", "AMR", "AMC", "ML", "MR", "MC", "DM", "DC", "DL", "DR", "WBL", "WBR", "GK",
];
export const FOOT_OPTIONS = ["Left", "Right", "Both"];
export const STATUS_OPTIONS = ["Expiring Soon", "On Loan", "Not On Loan", "Free Agent"];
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
  minRep: "5500",
  dynamicPct: true,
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
  avg_rating: "Average match rating (0–10 scale) across rated league appearances.",
  potm_p90: "Player of the Match awards per 90 minutes.",
  goals_p90: "Total goals scored per 90 minutes.",
  npxg_p90: "Non-penalty Expected Goals per 90 minutes (shot quality excluding penalties).",
  xg_p90: "Total Expected Goals (including penalties) per 90 minutes.",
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
  xa_p90: "Expected Assists (chance creation quality) per 90 minutes.",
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
  sot_faced_p90: "Shots on target faced per 90 minutes (lower is better).",
  goals_allowed_p90: "Goals conceded per 90 minutes (lower is better).",
  clean_sheet_pct: "Percentage of appearances ending in a clean sheet.",
};

export function getMetricDescription(meta) {
  if (!meta) return "";
  const base = METRIC_DESCRIPTIONS[meta.key] || meta.label || "";
  if (!base) return "";
  const dir = meta.higher_is_better === false ? "Lower is better" : "Higher is better";
  return base.includes("lower is better") ? base : `${base} (${dir})`;
}

export const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: "base" });
