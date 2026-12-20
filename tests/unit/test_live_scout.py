import re
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
from scouting.live_scout import PRESETS, charts_for
from scouting.live_scout import Pool, Scout, compatible_snapshot, label_position, live_metrics, matches, scatter, scale, weighted


class LiveTests(unittest.TestCase):
    def test_stat_guide_covers_every_metric(self):
        from scouting.live_scout import LABELS, GUIDE
        for key in (*LABELS, "score", "positionRank"):
            self.assertTrue(GUIDE["tips"].get(key), key)

    def test_packed_stats_match_full_metrics(self):
        from scouting.live_scout import PackedStats
        for goals in (None,0,5):
            patch=dict(Minutes=900,OverallGoals=goals,IsGoalkeeper="True",TotalSavePercentage=72)
            stats=PackedStats.from_live(patch)
            self.assertEqual(stats.copy(),live_metrics(patch))
            self.assertEqual(stats["goals"],goals)
            self.assertEqual(stats["save_pct"],72)
            self.assertIsNone(stats.get("missing"))
        with self.assertRaises(ValueError):
            PackedStats([1,2])

    def test_live_profile_cache_tracks_archive_and_preserves_missing_values(self):
        from scouting import build_moneyball as mb
        with TemporaryDirectory() as folder:
            source = Path(folder)/"GK.json"
            cache = source.with_suffix(".profiles")
            player = dict(img_id="42", uid="841", name="Keeper", value=None, wage=0,
                          goals_allowed_p90=1.25, goals=4)
            mb._write_json_atomic(source, {"players":[player]})
            self.assertEqual(mb.live_profiles(source), [player])
            cached, = mb.live_profiles(source)
            self.assertEqual(cached, {k:v for k,v in player.items() if k!="goals"})
            self.assertNotIn("club_rep", cached)
            cache.write_bytes(b"[")
            self.assertEqual(mb.live_profiles(source), [player])
            self.assertEqual(mb.live_profiles(source), [cached])
            mb._write_json_atomic(source, {"players":[dict(player,wage=800)]})
            self.assertEqual(mb.live_profiles(source)[0]["wage"], 800)
            self.assertEqual(mb.live_profiles(source), [dict(cached,wage=800)])

    def test_all_position_presets_follow_the_web_catalog(self):
        js=(Path(__file__).resolve().parents[2]/"scouting/app/modules/constants.js").read_text()
        catalog=js.split("export const SCATTER_PRESETS = {")[1].split("};")[0]
        web={group:[dict(label=label,x=x,y=y) for label,x,y in
                    re.findall(r'label: "([^"]+)", x: "([^"]+)", y: "([^"]+)"',body)]
             for group,body in re.findall(r'(\w+): \[(.*?)\]',catalog,re.S)}
        self.assertEqual(PRESETS,web)
        for group,presets in web.items():
            self.assertEqual(charts_for(group)[:len(presets)],presets)
        self.assertEqual([(p["x"],p["y"]) for p in charts_for("Squad")[:2]],
                         [("apps","score"),("apps","avg_rating")])

    def test_legend_and_focus_preserve_group(self):
        rows=[dict(name=str(i),img_id=str(i),x=i%10,y=i,managed=i==0) for i in range(200)]
        rows[-1]["x"]=1000
        opts=dict(x="x",y="y",shortlist=["1"],compare=["2"],benchmark="3")
        base=scatter(rows,opts,False)
        self.assertEqual(base["outside"],1)
        self.assertEqual(base["series"],[0,1,2,3,4])
        hidden=scatter(rows,dict(opts,hiddenSeries=["0"]),False)
        self.assertEqual(len(hidden["points"]),4)
        self.assertEqual(hidden["hidden"],195)
        self.assertEqual(scatter(rows,dict(opts,fullRange=True),False)["outside"],0)
        self.assertEqual(scatter(rows,dict(opts,benchmark="199"),False)["outside"],0)
        for field in ("mean","quadrants","extent","elite"):
            self.assertEqual(base[field],hidden[field])

    def test_outside_filter_preserves_zero_and_rejects_missing(self):
        opts=dict(bounds={"value":[1,15000000]},ranges={"value":"Is Not Between"})
        for value,expected in [(None,False),(0,True),(15000000,False),(16000000,True)]:
            self.assertEqual(matches(dict(_search="",value=value),opts),expected)

    def test_squad_chart_keeps_every_score_visible(self):
        for scores in ((48,51.3,97.5),(0,98,100),(96,97,98),(0,0.5,1)):
            rows=[dict(img_id=str(i),name=str(i),managed=True,apps=15,score=value)
                  for i,value in enumerate(scores)]
            plot=scatter(rows,dict(x="apps",y="score"),False)
            self.assertEqual(len(plot["points"]),len(rows))
            low,height=plot["extent"][2:]
            self.assertGreaterEqual(low,0)
            self.assertLessEqual(low+height,100)
            if min(scores)>40:
                self.assertGreater(low,0)

    def test_scatter_labels_stay_inside_the_chart(self):
        occupied = []
        first = label_position(1439, 425, 182, occupied)
        second = label_position(1439, 425, 182, occupied)
        self.assertLess(first[0]+182, 1439)
        self.assertGreaterEqual(abs(first[1]-second[1]), 25)
        self.assertIsNone(label_position(1439, 425, 182, occupied))

    def test_scatter_ticks_include_zero_and_negative_values(self):
        rows = [dict(managed=False, img_id=str(i), name=str(i), npxg_p90=x, xa_p90=y)
                for i,(x,y) in enumerate([(0, -0.4), (1.05, 0.6), (None, 1.8)])]
        plot = scatter(rows, {}, render=False)
        self.assertEqual(len(plot["points"]), 2)
        self.assertEqual(plot["extent"][:2], [0, 1.25])
        low, span = plot["extent"][2:]
        self.assertLess(low, -0.4)
        self.assertGreater(low+span, 0.6)
        self.assertEqual(len(scatter(rows[:1], {}, render=False)["points"]), 1)

    @patch("scouting.live_scout.mb.list_fm_saves", return_value=[])
    def test_new_career_without_an_archive(self, _):
        req = dict(date="2031-11-26", club="665", squad=["1","2","3"], view="Rankings",
                   changes={i:dict(Name="Player "+i,BestPositionShortString="ST (C)",
                                   Minutes=900,OverallGoals=int(i)) for i in ("1","2","3")},
                   image="",position="",group="Squad",options=dict(percentiles=True),page=0)
        with TemporaryDirectory() as folder:
            scout = Scout(Path(folder))
            rows = scout.respond(req)["rows"]
            self.assertEqual([p["source"] for p in rows], ["Live"]*3)
            self.assertEqual(rows[0]["percentiles"]["goals"],83)
            self.assertIsNone(rows[0]["percentiles"]["assists"])
            preview = scout.respond(dict(req,view="Scoring",changes={}))
            self.assertEqual(preview["rows"][0]["name"],"Player 3")
            detail = scout.respond(dict(req,view="Compare",image="1",changes={},options=dict(compare=["2"])))
            self.assertEqual(detail["compare"][0]["goals"],2)
            self.assertEqual(set(detail["candidates"]), {"2","3"})
            self.assertEqual(list(Path(folder).iterdir()), [])

    @patch("scouting.live_scout.mb.list_fm_saves", return_value=[])
    def test_archive_accepts_only_listed_files(self, _):
        with self.assertRaises(KeyError):
            Scout().respond(dict(options={}, export="archive:../old.fm"))

    def test_same_day_and_next_day_refresh(self):
        scout = Scout()
        scout.active,scout.compatible = True,False
        scout.meta = {"season_end_year":2032}
        scout.leagues = {}
        req = dict(date="2031-11-27", club="665", squad=["1"],
                   changes={i:dict(Name=i,BestPositionShortString="ST",Minutes=900, OverallGoals=int(i)) for i in ("1","2","3")})
        scout.ingest(req)
        def report():
            return scout.score(scout.row("1"), "ST", {"weights": {"goals_p90": 1}})
        before = report()
        scout.ingest(dict(req, changes={"1": dict(Minutes=990, OverallGoals=5)}))
        self.assertGreater(report()["score"], before["score"])
        self.assertEqual(report()["source"], "Live")
        scout.ingest(dict(req, date="2031-11-28", changes={}))
        self.assertEqual(report()["source"], "Live")
        self.assertEqual(report()["goals"], 5)
        scout.ingest(dict(req, date="2031-11-28", changes={"1": {"Minutes": 990}}))
        self.assertIsNone(report()["goals"])
        self.assertIsNone(report()["score"])

    def test_null_zero_nonzero(self):
        pool = Pool([dict(minutes=1000,goals_p90=x) for x in (0,1,2)],"ST",{"weights":{"goals_p90":1}})
        for goals,expected in [(None,None),(0,16.7),(2,83.3)]:
            row = live_metrics({"Minutes":90, "OverallGoals":goals})
            self.assertEqual(row["goals_p90"],goals)
            self.assertEqual(pool.metric(row,"goals_p90"),None if goals is None else round(expected))
            self.assertEqual(pool.score(row),None if goals is None else round(expected))
            self.assertIsNone(row["saves_p90"])
        self.assertEqual(weighted({"a":None,"b":82},{"a":10,"b":1}),82)
        self.assertEqual(weighted({"a":0,"b":82},{"a":1,"b":1}),41)

    def test_live_recalculation_without_files(self):
        old={"Minutes":1011,"OverallGoals":12,"OverallAssists":0,"OverallAverageRating":7.37857,
             "ExpectedGoals":11.8,"PressuresCompleted":21,"ShotAttempts":37,"ShotsOnTarget":25}
        before=live_metrics(old)
        self.assertEqual(before["goals_p90"],1.068)
        self.assertEqual(before["avg_rating"],7.38)
        self.assertEqual(before["assists"],0)
        self.assertEqual(before["pressures_cmp_p90"],1.869)
        after=live_metrics(dict(old,Minutes=1101,OverallGoals=14,OverallAssists=1))
        self.assertEqual(after["goals_p90"],1.144)
        self.assertEqual(after["assists"],1)
        pool=Pool([{"minutes":1000,"goals_p90":x} for x in (0,1.1,2)],"ST",{})
        self.assertGreater(pool.score(after,{"goals_p90":1}),pool.score(before,{"goals_p90":1}))

    def test_charts_filters_and_methods(self):
        p=dict(_search="victor",minutes=900,goals_p90=0,xa_p90=1,name="Víctor",img_id="2",managed=False)
        self.assertTrue(matches(p,{"search":"víctor","bounds":{"goals_p90":[0,0]}}))
        self.assertFalse(matches(p,{"bounds":{"assists":[0,0]}}))
        self.assertEqual(scale((0,1,2),2,False,"Min-max"),0)
        self.assertEqual(scale((0,1,2),1,True,"Z-score"),50)
        result=scatter([p],{"x":"goals_p90","y":"xa_p90"})
        self.assertEqual(result["points"][0][2],"2")
        self.assertTrue(result["chart"].startswith("iVBOR"))

class WorldTests(unittest.TestCase):
    def setUp(self):
        self.folder = TemporaryDirectory()
        self.addCleanup(self.folder.cleanup)
        self.scout = Scout(Path(self.folder.name))
        self.req = dict(world=True, date="2031-11-26", club="665", squad=["1"],
                        group="ST", view="Rankings", image="", position="", page=0,
                        size=1, options={"weights":{"goals_p90":1}}, changes={})

    def query(self, **kwargs):
        return self.scout.respond(dict(self.req, **kwargs))

    def test_continue_keeps_all_views_on_the_same_version(self):
        players = {str(i): dict(Index=i, ClubIndex=5, Name=f"Player {i}",
                   BestPositionShortString="ST", Minutes=900, OverallGoals=i) for i in range(1, 5)}
        before = self.query(changes=players)
        ranking = self.scout._results
        new = dict(date="2031-11-27", club="777", squad=["2"])
        reading = dict(new, stage=True, provisional=True, synced=False)
        self.query(**reading, view="Sync", changes={"1": dict(Index=1, Name="Leader", Minutes=990, OverallGoals=12)})
        self.query(**reading, view="Sync", changes={"2": dict(Index=2, Minutes=990, OverallGoals=0)},
                   removed=["3"], leagues={"New league": [1, 2]})
        during = self.query(**reading)
        self.assertIs(self.scout._results, ranking)
        for key in ("date", "clubImage", "count", "rows", "provisional"):
            self.assertEqual(during[key], before[key])
        self.assertEqual(self.scout.squad, {"1"})
        self.assertNotIn("New league", self.scout.coefficients)
        self.assertEqual(self.query(**reading, view="Report", image="1")["player"]["goals"], 1)
        self.assertEqual(self.query(**reading, view="Point", point="2")["player"]["goals"], 2)
        self.assertFalse(self.query(**reading, view="Suggest", text="leader")["suggestions"])
        self.assertTrue(self.query(**new, view="Publish", changes={"4": dict(Index=4, Minutes=940)})["published"])
        after = self.query(**new)
        self.assertEqual((after["date"], after["clubImage"], after["count"]), ("2031-11-27", "777", 3))
        self.assertEqual(self.scout.squad, {"2"})
        self.assertIn("New league", self.scout.coefficients)
        self.assertEqual(after["rows"][0]["name"], "Leader")
        self.assertEqual(self.query(**new, view="Report", image="2")["player"]["goals"], 0)
        self.assertIsNone(self.scout.live["4"]["metrics"]["goals"])
        self.assertTrue(self.query(**new, view="Suggest", text="leader")["suggestions"])

    def test_publish_failure_preserves_cache_until_retry(self):
        from scouting.live_scout import CheckpointWriter, PackedStats
        path = Path(self.folder.name) / "snapshot.gz"
        key = "2026|665|2031-11-26/GameDate|1=1"
        self.query(view="Warm", changes={str(i): dict(Index=i, ClubIndex=5, Name=f"Player {i}",
                   BestPositionShortString="ST", Minutes=900, OverallGoals=i) for i in range(1, 3)})
        self.scout.checkpoint(path, key, 2)
        saved = path.read_bytes()
        self.query(view="Sync", stage=True, changes={"1": dict(Index=1, Minutes=990, OverallGoals=8)})
        updated = dict(view="Publish", date="2031-11-27", changes={"2": dict(Index=2, Minutes=990, OverallGoals=4)})
        with patch.object(PackedStats, "from_live", side_effect=[PackedStats.from_live(dict(Minutes=990)), ValueError]):
            with self.assertRaises(ValueError):
                self.query(**updated)
        self.assertEqual(self.query(stage=True)["rows"][0]["goals"], 2)
        self.assertEqual(self.scout.live["1"]["metrics"]["goals"], 1)
        writer = CheckpointWriter()
        self.addCleanup(writer.executor.shutdown)
        newer = key.replace("11-26", "11-27")
        self.assertFalse(writer.submit(self.scout, dict(snapshot=str(path), identity=newer, count=2))["saved"])
        self.assertEqual(path.read_bytes(), saved)
        self.query(view="Publish", date="2031-11-27")
        self.assertEqual(self.scout.live["1"]["metrics"]["goals"], 8)
        self.assertEqual(self.scout.live["2"]["metrics"]["goals"], 4)
        self.scout.checkpoint(path, newer, 2)
        self.scout = Scout(path.parent)
        self.query(view="Restore", snapshot=str(path), identity=newer.replace("11-27", "11-28"),
                   fixtures=True, fingerprints=True)
        result = self.query(stage=True, date="2031-11-28")
        self.assertEqual(result["date"], "2031-11-27")
        self.assertEqual(result["rows"][0]["goals"], 8)
        self.query(view="Publish", date="2031-11-28")
        self.assertEqual(self.scout.date, "2031-11-28")

    def test_overlapping_clocks_replace_totals_without_losing_biography(self):
        self.query(view="Sync", changes={"1": dict(Index=1, ClubIndex=5, Name="Old", Minutes=900, OverallGoals=0)})
        self.query(view="Sync", stage=True, changes={"1": dict(Index=1, Name="New", Minutes=990, OverallGoals=9)})
        self.query(view="Sync", stage=True, changes={"1": dict(Index=1, Minutes=1020)})
        self.query(view="Publish")
        self.assertEqual(self.scout.live["1"]["name"], "New")
        self.assertIsNone(self.scout.live["1"]["metrics"]["goals"])

    def test_background_feed_defers_archive_until_first_view(self):
        with patch.object(self.scout, "load", wraps=self.scout.load) as load:
            result = self.query(view="Warm", changes={"1":dict(Index=4, Name="One",
                BestPositionShortString="ST", Minutes=900, OverallGoals=0)})
            self.assertTrue(result["ready"] and result["active"] and result["ack"])
            self.assertEqual((result["observed"], result["ranked"]), (1, 1))
            self.query(view="Sync", changes={"1":dict(Index=4, Minutes=990, OverallGoals=1)})
            load.assert_not_called()
            self.assertEqual(self.query(group="Search")["rows"][0]["goals"], 1)
            load.assert_called_once()

    def test_compact_restore_survives_file_replacement_and_updates(self):
        from scouting.live_scout import CheckpointWriter
        key = "2026|665|2031-11-26/GameDate { Data1 = 112, Type = FmdateSiDate }|1=1"
        path = Path(self.folder.name) / "snapshot.gz"
        self.query(view="Sync", changes={
            str(i): dict(Index=i, ClubIndex=5, Name=f"Player {i}", IsPersonFemale="False",
                         Minutes=None, NoGames=True) for i in range(1, 10001)})
        self.query(view="Sync", changes={"1":dict(Index=1, Minutes=990, OverallGoals=0)})
        self.scout.checkpoint(path, key, 10000)
        self.scout = Scout(path.parent)
        response = self.query(view="Restore", snapshot=str(path), identity=key, fixtures=True, fingerprints=True)
        self.assertEqual(len(response["directory"]), 10000)
        self.assertEqual(self.query(view="Warm")["ranked"], 1)
        self.assertTrue(self.scout._deferred_rows)
        writer = CheckpointWriter()
        self.addCleanup(writer.executor.shutdown)
        self.assertTrue(writer.submit(self.scout, dict(identity=key, count=10000, snapshot=str(path)))["saved"])
        self.assertTrue(self.scout._deferred_rows)
        path.write_bytes(b"replaced")
        self.query(view="Sync", changes={"2":dict(Index=2, Minutes=900, OverallGoals=3)})
        self.assertFalse(self.scout._deferred_rows)
        self.assertEqual(self.scout.live["1"]["metrics"]["goals"], 0)
        self.assertEqual(self.scout.live["2"]["metrics"]["goals"], 3)
        self.assertNotIn("metrics", self.scout.live["3"])
        self.assertEqual(len(self.scout.live), 10000)

    @patch("scouting.live_scout.mb.list_fm_saves", return_value=[{"name":"Example.fm","path":"/tmp/Example.fm"}])
    def test_only_archive_picker_lists_saves(self, saves):
        self.query(view="Sync", changes={"1":dict(Name="A",BestPositionShortString="ST",Minutes=910,OverallGoals=4)})
        self.query()
        self.query(view="Report",image="1")
        self.query(group="Search")
        saves.assert_not_called()
        picker=self.query(export="list")
        self.assertTrue(picker["chooseSave"])
        self.assertEqual(picker["saves"],["Example.fm"])
        saves.assert_called_once()

    def test_snapshot_requires_same_roster_and_never_previews_future_results(self):
        key = "24/9/2026|665|2031-11-26/GameDate 123|1=42,2=99,3=87"
        self.assertTrue(compatible_snapshot(key,key))
        self.assertTrue(compatible_snapshot(key,key.replace("11-26","11-27")))
        for change in ("11-25","12-06"):
            self.assertFalse(compatible_snapshot(key,key.replace("11-26",change)))
        for change in ("665","2026","1=42","2=99"):
            self.assertFalse(compatible_snapshot(key,key.replace(change,"999")))

    def test_world_cache_is_provisional_until_checked(self):
        path = Path(self.folder.name) / "moneyball.world.gz"
        self.query(view="Sync", changes={
            str(i): dict(Index=100+i, ClubIndex=20, Name=f"P{i}", BestPositionShortString="ST",
                         Minutes=900, OverallGoals=v) for i,v in enumerate((None, 0, 3), 1)})
        original = self.query(size=5)
        self.scout.checkpoint(path, "A", 4)
        self.assertFalse(path.exists())
        self.scout.checkpoint(path, "A", 3)
        self.scout = Scout(path.parent)
        self.assertEqual(self.scout.restore(path, "B"), [])
        self.assertFalse(self.scout.live)
        response = self.query(view="Restore", identity="A", snapshot=str(path))
        self.assertEqual(response["directory"], [(101,"1",20), (102,"2",20), (103,"3",20)])
        result = self.query(size=5, provisional=True)
        self.assertEqual([p["source"] for p in result["rows"]], ["Cached"]*3)
        self.assertEqual([p["goals"] for p in result["rows"]], [3,0,None])
        self.assertEqual([p["score"] for p in result["rows"]], [p["score"] for p in original["rows"]])
        self.assertEqual(self.query(group="Search", options={"search":"P2"})["count"], 1)
        self.query(view="Sync", changes={"3":dict(Index=103, Minutes=900, OverallGoals=3)})
        self.assertFalse(self.scout.snapshot_dirty)
        self.assertEqual(self.scout.current_row("3")["source"], "Live")
        self.query(view="Sync", changes={"2":dict(Index=102, Minutes=990, OverallGoals=4)}, removed=["1"])
        self.assertEqual(self.query()["rows"][0]["name"], "P2")
        self.assertEqual(self.query()["count"],2)
        self.assertFalse(self.scout.pending)
        self.assertTrue(self.scout.snapshot_dirty)

    def test_restore_free_agent_and_validate_in_background(self):
        path = Path(self.folder.name) / "moneyball.world.gz"
        key = "24/9/2026|665|2031-11-26/GameDate 123|1=42,2=99,3=87"
        self.query(view="Sync", changes={"4":dict(Index=19, ClubIndex=0, Name="Free agent",
                    BestPositionShortString="ST", NoGames=True, Minutes=None)})
        self.assertTrue(self.query(view="Checkpoint", snapshot=str(path), identity=key, count=1)["saved"])
        self.scout=Scout(path.parent)
        self.assertEqual(self.scout.restore(path,key.replace("11-26","11-27")), [(19,"4",-1)])
        self.assertEqual(self.query(group="Search")["pending"], 1)
        self.assertEqual(self.query()["count"],0)
        unchanged=self.query(view="Sync",changes={"4":dict(Index=19, NoGames=True, Minutes=None)})
        self.assertFalse(unchanged["updated"])
        self.assertEqual(self.query(group="Search")["pending"], 0)
        self.assertTrue(self.query(view="Sync",changes={"4":dict(Index=19,ClubIndex=11,Name="First match",
                        Minutes=90,OverallGoals=0)})["updated"])
        self.assertEqual(self.query()["rows"][0]["goals"],0)

    def test_background_check_after_profile_preserves_ranking_and_league(self):
        patch1 = dict(Index=45, Minutes=930, OverallGoals=0)
        self.query(view="Sync", changes={"9":dict(patch1, Name="Nine", BestPositionShortString="M (C)",
                                                      League={"Goals":0})})
        self.query(group="CM")
        with patch.object(self.scout, "_rank", wraps=self.scout._rank) as rank:
            self.assertFalse(self.query(view="Sync",changes={"9":patch1})["updated"])
            self.query(group="CM")
            rank.assert_not_called()
        self.assertEqual(self.scout.live["9"]["leagueStats"], {"Goals":0})
        self.assertTrue(self.query(view="Sync",changes={"9":dict(patch1, OverallGoals=2)})["updated"])
        self.assertEqual(self.query(group="CM")["rows"][0]["goals"],2)
        self.assertTrue(self.query(view="Sync",changes={"9":dict(patch1, OverallGoals=2, Age=22)})["updated"])
        self.assertEqual(self.query(group="CM")["rows"][0]["age"],22)

    def test_truncated_world_cache_leaves_no_partial_results(self):
        path=Path(self.folder.name) / "moneyball.world.gz"
        self.query(view="Sync", changes={"1":dict(Index=11, ClubIndex=0, Name="A", NoGames=True, Minutes=None)})
        self.scout.checkpoint(path, "A", 1)
        path.write_bytes(path.read_bytes()[:-4])
        self.scout = Scout(path.parent)
        with patch("sys.stderr"):
            self.assertEqual(self.scout.restore(path, "A"), [])
        self.assertEqual(self.query(group="Search")["count"],0)

    def test_unopened_player_changes_leader_and_peers_without_save(self):
        self.query(view="Sync", changes={str(i):dict(Index=i, Name=f"Striker {i}",
            BestPositionShortString="ST (C)", Minutes=900, OverallGoals=i) for i in range(1,5)})
        before = self.query()
        self.assertEqual(before["count"],4)
        self.assertEqual(before["rows"][0]["name"],"Striker 4")
        self.assertFalse(before["requests"])
        self.query(view="Sync",changes={"2":{"Minutes":990,"OverallGoals":7}})
        self.assertEqual(self.query()["rows"][0]["name"],"Striker 2")
        self.assertLess(self.query(page=1)["rows"][0]["score"],before["rows"][0]["score"])
        self.query(view="Sync",date="2031-11-27",changes={"2":{"Minutes":None,"NoGames":True}})
        self.assertEqual(self.query(date="2031-11-27")["count"],3)
        self.assertEqual(self.query(removed=["4"])["rows"][0]["name"],"Striker 3")
        self.assertEqual(list(Path(self.folder.name).iterdir()),[])

    def test_selection_and_search_follow_live_rows(self):
        self.query(view="Sync",changes={
            "1":dict(Name="Alan",BestPositionShortString="ST",Minutes=900,OverallGoals=0),
            "2":dict(Name="Ben",BestPositionShortString="ST",Minutes=901,OverallGoals=2)})
        first=self.query()
        with patch.object(self.scout,"_rank",wraps=self.scout._rank) as rank:
            opts=dict(self.req["options"],compare=["2","1"],percentiles=True)
            selected=self.query(options=opts)
            self.assertEqual(selected["selection"],{"2":"Ben","1":"Alan"})
            self.assertEqual(first["count"],selected["count"])
            rank.assert_not_called()
            self.assertEqual(self.query(group="Shortlist",options=dict(opts,shortlist=["1"]))["count"],1)
            self.assertEqual(self.query(group="Shortlist",options=dict(opts,shortlist=[]))["count"],0)
        self.query(view="Sync",changes={"1":{"Club.ShortName":"Hull City"}})
        row=self.query(group="Search",options={"search":"hull"})["rows"][0]
        self.assertEqual(row["name"],"Alan")
        self.assertEqual(self.query(view="Filters")["choices"]["club"],["Hull City"])
        self.assertEqual(self.query(view="Views")["rows"],[])

    def test_split_biography_and_stat_batches(self):
        self.query(view="Sync",changes={"8":dict(Minutes=950, OverallGoals=0)})
        self.query(view="Sync",changes={"8":{"Name":"Raúl","Club.ShortName":"City","BestPositionShortString":"ST (C)"}})
        p=self.query(options={"search":"raul"})["rows"][0]
        self.assertEqual((p["goals"],p["assists"],p["club"]),(0,None,"City"))
        self.query(view="Sync",changes={"8":dict(Minutes=950, OverallGoals=5)})
        self.assertEqual(self.query()["rows"][0]["goals"],5)

    def test_fallback_archive_id_cannot_attach_another_players_contract(self):
        self.query(changes={"8":dict(Name="Raúl",BestPositionShortString="ST",Minutes=950,OverallGoals=0)})
        self.scout.compatible=True
        self.scout.players["8"]=dict(uid="8",name="Another player",wage=57000)
        self.assertNotIn("wage",self.scout.current_row("8"))
        self.scout.players["8"]["name"]="Raul"
        self.assertEqual(self.scout.current_row("8")["wage"],57000)

    def test_native_chart_and_report_use_the_same_scores(self):
        self.query(view="Sync", changes={
            "1":dict(Name="A",BestPositionShortString="ST (C)",NaturalPositionShortString="AM (RL), ST (C)",
                     Minutes=990,OverallGoals=11,OverallAssists=0),
            "2":dict(Name="B",BestPositionShortString="ST (C)",Minutes=990,OverallGoals=2),
            "3":dict(Name="C",BestPositionShortString="ST (C)",Minutes=990,OverallGoals=0)})
        self.assertEqual(self.query(group="W")["count"],1)
        report=self.query(view="Report",image="1",provisional=True)
        self.assertTrue(report["provisional"])
        facts=self.query(view="Player info",image="1",provisional=False)
        self.assertFalse(facts["provisional"])
        self.assertEqual(facts["positionRank"],report["positionRank"])
        self.assertEqual((report["positionRank"],report["positionCount"]),(1,3))
        self.assertEqual(report["player"]["score"],self.query()["rows"][0]["score"])
        self.assertEqual(len(report["axes"]),len(report["series"][0]))
        self.assertEqual(len(report["series"][0]),1)
        full=self.query(view="Report",image="1",options={})
        self.assertIn(None,full["series"][0])
        plot=self.query(view="Scatter",options={"x":"goals","y":"assists"})
        self.assertEqual(plot["chart"],"")
        self.assertEqual(plot["points"][0][2:],["1","A",11,0,1])
        self.assertEqual(len(plot["extent"]),4)
        self.query(view="Sync", changes={"3":dict(Minutes=1080,OverallGoals=18)})
        self.assertEqual(self.query(view="Report",image="1")["positionRank"],2)

    def test_suggestions_and_search_page_do_not_rank_every_result(self):
        self.query(view="Sync", changes={str(i):dict(Index=i, Name=f"Raúl {i}", Minutes=900,
            BestPositionShortString="ST",OverallGoals=i) for i in range(1,50)})
        with patch.object(self.scout,"_rank",side_effect=AssertionError):
            hits=self.query(group="Search",view="Suggest",text="raul 2")["suggestions"]
            self.assertEqual(len(hits),8)
            self.assertEqual(hits[0][0],"2")
            rows=self.query(group="Search",options={"search":"raúl"},size=3)
            self.assertEqual((rows["count"],len(rows["rows"])),(49,3))
        self.query(view="Sync",changes={"2":{"Name":"New Name"}})
        self.assertEqual(self.query(group="Search",view="Suggest",text="new")["suggestions"][0][0],"2")
        self.assertEqual(self.query(group="GK",view="Suggest",text="raul")["suggestions"],[])

    def test_delta_restore_and_same_day_rollback(self):
        path=Path(self.folder.name)/"snapshot.gz"
        key="2026|665|2031-11-26/GameDate { Data1 = 112, Type = FmdateSiDate }|1=10"
        earlier=key.replace("112","111")
        self.assertTrue(compatible_snapshot(earlier,key))
        self.assertFalse(compatible_snapshot(key,earlier))
        self.query(view="Sync",changes={"1":dict(Index=10,ClubIndex=5,Name="One",Minutes=990,
            OverallAverageRating=7.25,StartingAppearances=11,SubAppearances=0,OverallGoals=5),
            "2":dict(Index=11,ClubIndex=0,Name="Two",NoGames=True,Minutes=None)})
        self.scout.checkpoint(path,key,2)
        self.scout=Scout(path.parent)
        restore=self.query(view="Restore",snapshot=str(path),identity=earlier,fingerprints=True,fixtures=True)
        self.assertTrue(restore["rollback"])
        self.assertFalse(restore["fixtures"])
        self.assertEqual(restore["directory"][0],(10,"1",5,11,990,7.25))
        self.assertEqual(self.query(group="Search")["count"],0)
        result=self.query(group="Search",verified=["2"],changes={"1":dict(Index=10,Minutes=900,OverallGoals=0)})
        self.assertEqual(result["pending"],0)
        self.assertEqual(result["rows"][0]["goals"],0)
        self.assertEqual(result["count"],2)
        self.scout=Scout(path.parent)
        self.query(view="Restore",snapshot=str(path),identity=key,fingerprints=True)
        self.query(view="Warm")
        self.assertFalse(self.query(view="Sync",verified=["1","2"])["updated"])
        self.assertFalse(self.scout.pending)
        self.assertFalse(self.scout.snapshot_dirty)
        self.scout=Scout(path.parent)
        ready=self.query(view="Restore",snapshot=str(path),identity=key,fingerprints=True,fixtures=True)
        self.assertTrue(ready["fixtures"])
        self.assertFalse(self.scout.pending)
        self.assertEqual(len(self.scout.live),2)

    def test_keeper_chart_uses_a_matched_archive_pair_only(self):
        self.query()
        s=self.scout
        s.compatible=True
        s.meta["in_game_date"]=s.date
        opts=dict(x="sot_faced_p90",y="goals_allowed_p90")
        rows=[dict(img_id=str(i),club_img_id="665",goals_allowed_p90=7) for i in range(3)]
        for i,n in enumerate((None,0,3.6)):
            s.players[str(i)]=dict(club_img_id="665")
            s.keeper_charts[str(i)]=dict(sot_faced_p90=n,goals_allowed_p90=1)
        plotted,source=s.chart_rows(rows,opts)
        self.assertIn(s.date,source)
        self.assertEqual([p["sot_faced_p90"] for p in plotted],[None,0,3.6])
        self.assertEqual(plotted[0]["goals_allowed_p90"],1)
        self.assertEqual(rows[0]["goals_allowed_p90"],7)
        rows[0]["club_img_id"]="111"
        self.assertIsNone(s.chart_rows(rows,opts)[0][0]["goals_allowed_p90"])
        s.meta["in_game_date"]="2031-11-27"
        self.assertEqual(s.chart_rows(rows,opts)[0],[])

    def test_same_club_possession_adjustment(self):
        self.query()
        s=self.scout
        s.compatible=True
        s.players["1"]=dict(club_img_id="665",club_est_poss_pct=60)
        s.live["1"]=dict(name="A",img_id="1",club_img_id="665")
        pool=Pool([dict(minutes=990,padj_tackles_p90=n) for n in (0,1,2.5)],"CB",{"weights":{"padj_tackles_p90":1}})
        for value,result,score in [(None,None,None),(0,0,17),(2,2.5,83)]:
            s.live["1"]["metrics"]=dict(tackles_cmp_p90=value,minutes=990)
            player=s.row("1")
            self.assertEqual(player.get("padj_tackles_p90"),result)
            self.assertEqual(pool.metric(player,"padj_tackles_p90"),score)
            self.assertEqual(pool.score(player),score)
        s.players["1"]["club_est_poss_pct"]=0
        self.assertEqual(s.row("1")["padj_tackles_p90"],1)
        s.live["1"]["club_img_id"]="999"
        self.assertNotIn("padj_tackles_p90",s.row("1"))

    def test_shortlist_search_and_league_order(self):
        players={i:dict(Index=int(i),Name="Player "+i,Minutes=950,BestPositionShortString="ST",
                  **{"Club.UniqueId":"665","Division.Name":"Home"}) for i in ["1","2"]}
        opts=dict(shortlist=["1","2"],notes={"1":"left foot"})
        results=self.query(group="Shortlist",options=opts,changes=players,
                           leagues={"Home":[0,1],"B":[2,3],"C":[2,4],"D":[4,1]})
        self.assertEqual(self.scout.order_leagues(["B","Home","Unknown","C","D"]),["Home","D","C","B","Unknown"])
        self.assertEqual(results["rows"][0]["img_id"],"2")
        by_note=self.query(group="Shortlist",options=dict(opts,search="left",shortPosition="ST"))
        self.assertEqual(by_note["rows"][0]["img_id"],"1")
        self.assertEqual(self.query(group="Shortlist",options=dict(opts,shortPosition="GK"))["count"],0)

    def test_scatter_group_averages_and_zoom(self):
        rows=[dict(img_id=str(i),name=str(i),managed=False,x=x,y=y)
              for i,(x,y) in enumerate([(0,1),(0,0),(1,1),(1,0),(None,0)])]
        result=scatter(rows,dict(x="x",y="y"),False)
        self.assertEqual(result["mean"],[.5,.5])
        self.assertEqual([q["count"] for q in result["quadrants"]],[1]*4)
        zoom=scatter(rows,dict(x="x",y="y",zoom=2),False)
        self.assertEqual(zoom["quadrants"],result["quadrants"])
        self.assertEqual(zoom["mean"],result["mean"])
        one=scatter(rows[:1],dict(x="x",y="y"),False)
        self.assertEqual(one["mean"],[0,1])
        self.assertEqual(sum(q["count"] for q in one["quadrants"]),1)

    def test_filters_refresh_only_when_player_choices_change(self):
        one=dict(Index=1, Name="Player", Age=19, Minutes=950, OverallGoals=1,
                 BestPositionShortString="ST", **{"Club.ShortName":"Hull"})
        self.query(view="Sync",changes={"1":one})
        initial=self.query(view="Filters")["choices"]
        self.assertEqual(initial["club"],["Hull"])
        self.assertFalse(self.query(view="Sync",changes={"1":one})["updated"])
        self.query(view="Sync",changes={"1":dict(Index=1,Minutes=1040,OverallGoals=2)})
        self.assertIs(initial,self.query(view="Filters")["choices"])
        self.query(view="Sync",changes={"1":{"Club.ShortName":"City"}})
        self.assertEqual(self.query(view="Filters")["choices"]["club"],["City"])
        opts=dict(search="city",club=["City"],bounds={"minutes":[1000,None],"age":[None,20]})
        self.assertEqual(self.query(group="Search",options=opts)["count"],1)
        opts["bounds"]["age"]=[21,None]
        self.assertEqual(self.query(group="Search",options=opts)["count"],0)
        self.assertEqual(self.query(view="Suggest",text="city",group="Search",options=opts)["suggestions"],[])

    def test_sorted_report_navigation_and_pin(self):
        players={i:dict(Name="Player "+i,BestPositionShortString="ST",Minutes=900,OverallGoals=goals,Age=age)
                 for i,age,goals in [("1",25,4),("2",21,1),("3",21,3),("4",21,None)]}
        opts=dict(sort="age",ascending=True,then=["-goals"],weights={"goals":-1.5})
        table=self.query(changes=players,options=opts,size=2)
        self.assertEqual([p["img_id"] for p in table["rows"]],["3","2"])
        compare=self.query(view="Compare",image="2",options=dict(opts,pin="1",pinGroup="ST",compare=["4","3"],sequence=table["sequence"]))
        self.assertEqual((compare["previous"],compare["following"],compare["rowNumber"],compare["totalRows"]),("3","4",2,4))
        self.assertEqual([p["img_id"] for p in compare["compare"]],["1","4","3"])
        metric=next(m for m in compare["metrics"] if m["key"]=="goals")
        self.assertEqual(metric["pct"],compare["player"]["score"])
        self.assertEqual(metric["scores"][1],None)
        self.assertLess(metric["scores"][0],metric["pct"])
        self.assertTrue(self.query(view="Report",image="2",options=dict(pin="1",pinGroup="GK"))["crossPin"])

    def test_unavailable_weights_and_suggestions(self):
        players={i:dict(Name="Player "+i,BestPositionShortString="ST",Minutes=900,OverallGoals=goals)
                 for i,goals in [("1",0),("2",2),("3",None)]}
        opts={"weights":{"goals":1.5,"cont_minutes":2}}
        preview=self.query(view="Scoring",changes=players,options=opts)
        self.assertIn("goals",preview["available"])
        self.assertNotIn("cont_minutes",preview["available"])
        for i,n in [("1",0),("2",2),("3",None)]:
            result=self.query(view="Report",image=i,options=opts)
            goal=next(m for m in result["metrics"] if m["key"]=="goals")
            self.assertEqual(goal["value"],n)
            self.assertEqual(result["player"]["score"],goal["pct"])
            self.assertEqual(goal["pct"] is None,n is None)
        outside=self.query(view="Suggest",text="Player 1",options=dict(bounds=dict(minutes=[1200,None])))
        self.assertEqual(outside["suggestions"],[])
        self.assertEqual(outside["profiles"][0][0],"1")

    def test_saved_shortlist_fallback_and_filtered_csv(self):
        import csv
        saved=dict(img_id="7",name="Seven",position_groups=["ST"],minutes=140,group="ST",score=58,gender="Men")
        opts=dict(gender="Men",shortlist=["7"],snapshots={"7":saved},search="try",
                  notes={"7":"=try, later"},exportColumns=["name","minutes","score"])
        with patch("scouting.live_scout.destination",return_value=Path(self.folder.name)/"test.csv"):
            result=self.query(group="Shortlist",options=opts,export="columns")
        self.assertEqual(result["count"],1)
        self.assertIsNone(result["rows"][0]["score"])
        self.assertEqual(result["rows"][0]["saved_score"],58)
        with open(result["file"],encoding="utf-8-sig") as f:
            self.assertEqual(list(csv.reader(f)),[["Name","Minutes","Role Score","Note"],["Seven","140","","'=try, later"]])
        profile=self.query(view="Report",image="7",options=opts)
        self.assertEqual(profile["player"]["source"],"Shortlist snapshot")

    def test_guide_matches_web(self):
        from scouting.live_scout import GUIDE,GROUPS
        js=(Path(__file__).resolve().parents[2]/"scouting/app/modules/constants.js").read_text()
        self.assertEqual(set(GUIDE["pairs"]),set(GROUPS))
        for pos,(a,b) in GUIDE["pairs"].items():
            self.assertIn(f'{pos}: ["{a}", "{b}"]',js.split("export const PROGRESSION_AXES = {")[1])
        descriptions=js.split("export const METRIC_DESCRIPTIONS = {")[1].split("};")[0]
        self.assertEqual(GUIDE["tips"],dict(re.findall(r'^  (\w+): "(.+)",$',descriptions,re.M)))


    def test_legacy_archive_and_duplicate_player_ids(self):
        import json
        from scouting.live_scout import GROUPS
        root=self.scout.folder
        folder=root/"2030-31"/"data"
        folder.mkdir(parents=True)
        (root/"index.json").write_text(json.dumps(dict(latest_season="2030-31",seasons=[dict(season="2030-31")])))
        (folder/"meta.json").write_text(json.dumps(dict(club_uid="665",club_img_id="665",club_short_name="Hull",
                                                      in_game_date="2031-05-28",season_end_year=2031)))
        good=dict(img_id="1",name="Available",uid="11",minutes=900,goals_p90=1)
        for group in GROUPS:
            people=[good,dict(good,img_id="2",uid=group)] if group in ("ST","CM") else []
            (folder/f"{group}.json").write_text(json.dumps({"players":people}))
        result=self.query(options=dict(season="2030-31",weights={"goals_p90":1}))
        self.assertEqual(result["count"],1)
        self.assertEqual(set(result["rows"][0]["position_groups"]),{"ST","CM"})
        self.assertEqual(self.scout.ambiguous,{"2"})
        self.assertEqual(self.scout.members("ST"),["1"])


class PopulationTests(unittest.TestCase):
    def setUp(self):
        folder=TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.scout=Scout(Path(folder.name))
        self.opts={"weights":{"goals_p90":1}}
        self.req=dict(date="2031-11-26",club="665",squad=["1"],view="Rankings",group="Search",
                      options=self.opts,image="",position="",page=0,size=30,changes={})
        rows={}
        for i,(name,goals,female,league) in enumerate([
                ("A",0,False,"First"),("B",2,False,"Second"),("C",5,True,"Women"),
                ("D",9,True,"Women"),("E",None,True,"Women")],1):
            rows[str(i)]={"Index":i,"ClubIndex":i,"Name":name,"Minutes":900,"BestPositionShortString":"ST",
                          "OverallGoals":goals,"IsPersonFemale":str(female),
                          "Club.UniqueId":"665","Division.Name":league}
        groups={"First":dict(nation="England",europe=True,playable=True),
                "Second":dict(nation="England",europe=True,playable=False),
                "Women":dict(nation="England",women=True,europe=True,playable=False)}
        self.query(view="Sync",changes=rows,leagueGroups=groups,
                   leagues={"First":[1,100],"Second":[1,50],"Women":[1,101]})

    def query(self,**params):
        return self.scout.respond(dict(self.req,**params))

    def test_compare_prioritises_club_then_shortlist_for_selected_position(self):
        rows = {str(i): {"Index":i,"Name":name,"Minutes":900,"OverallGoals":i,
                          "BestPositionShortString":position,"IsPersonFemale":"False",
                          "Club.UniqueId":club,"Division.Name":"Second"}
                for i,name,position,club in [(6,"Zed","ST","665"),(7,"Aaron","ST","777"),
                                              (8,"Bea","ST","777"),(9,"Andy","GK","665")]}
        result = self.query(view="Compare",image="2",changes=rows,
                            options=dict(self.opts,shortlist=["6","8","9"],profileLeague="Current league"))
        self.assertEqual(list(result["candidates"]), ["1","6","8","7"])
        self.assertTrue(result["candidates"]["6"].startswith("My club"))
        self.assertTrue(result["candidates"]["8"].startswith("Shortlist"))

    def test_report_league_scope_changes_scores_not_search_or_raw_stats(self):
        opts = dict(self.opts,leagueGroup="Playable leagues",compare=["1"])
        report = self.query(view="Compare",image="2",options=opts)
        self.assertEqual((report["peers"],report["positionCount"],report["estimatedRank"]), (1,2,True))
        self.assertEqual(report["series"], [[50],[50]])
        self.assertEqual(report["axisValues"], [[.2],[0]])
        all_opts = dict(opts,profileLeague="All leagues")
        other = self.query(view="Compare",image="2",options=all_opts)
        self.assertEqual(other["series"], [[75],[25]])
        self.assertEqual(other["positionRank"],1)
        self.assertEqual(other["peers"],2)
        self.assertEqual(self.query(options=all_opts)["count"],1)
        empty = self.query(view="Report",image="2",options=dict(opts,profileLeague="Outside Europe"))
        self.assertEqual(empty["peers"],0)
        self.assertIsNone(empty["player"]["score"])
        self.assertIsNone(empty["metrics"][0]["pct"])
        self.assertEqual(empty["player"]["goals"],2)
        self.assertNotIn("positionRank",empty)
        self.assertTrue(all(value is None for value in empty["roles"].values()))
        self.assertEqual(self.query(view="Statistics",image="2",options=opts)["player"]["score"],50)

    def test_league_filters_during_restore_and_incomplete_player_refresh(self):
        from scouting.live_scout import CheckpointWriter
        path = self.scout.folder / "snapshot.gz"
        key = "2026|665|2031-11-26/GameDate|1=1"
        newer = key.replace("11-26", "12-03")
        # Earlier checkpoints have player divisions but no league catalogue.
        self.scout.league_groups.clear()
        self.scout.coefficients.clear()
        self.scout.checkpoint(path, key, 5)
        def restore():
            self.scout = Scout(path.parent)
            self.query(view="Restore", snapshot=str(path), identity=newer, fixtures=True, fingerprints=True)
        restore()
        reading = dict(stage=True, date="2031-12-03", synced=False, provisional=True)
        europe = dict(leagueGroup="Europe", bounds={"minutes":[900,None]})
        self.assertTrue(self.query(**reading, group="ST", options=europe)["leaguePending"])
        waiting=self.query(**reading, view="Report", image="1", options=dict(self.opts,profileLeague="Europe"))
        self.assertTrue(waiting["peerPending"])
        self.assertEqual(waiting["peers"],0)
        self.assertIsNone(waiting["player"]["score"])
        self.assertTrue(self.query(**reading, options=dict(europe, club=["Hull"], reconcileClubs=True))["selectedClubs"])
        self.assertEqual(self.query(**reading, options=dict(leagueGroup="Current league"))["count"], 1)
        groups = {"7":dict(id=7, name="First", clubs=[1], nation="England", level=1, europe=True, playable=True),
                  "8":dict(id=8, name="Second", clubs=[2], nation="Brazil", level=1, europe=False, playable=False)}
        update = self.query(**reading, view="Sync", leagueGroups=groups, leagues={"7":[1,100],"8":[2,90]},
                            changes={"1":dict(Index=1, Minutes=990, OverallGoals=7)})
        self.assertTrue(update["updated"])
        scoped=self.query(**reading, view="Report", image="1", options=dict(self.opts,profileLeague="Europe"))
        self.assertFalse(scoped["peerPending"])
        self.assertEqual(scoped["peers"],1)
        self.assertEqual(scoped["player"]["score"],50)
        for group in ("Search", "ST"):
            for choice in ("Current nation","Playable leagues","Europe","Europe · top 5","Outside Europe"):
                result = self.query(**reading, group=group, options=dict(europe,leagueGroup=choice))
                self.assertFalse(result.get("leaguePending"))
                self.assertEqual(result["date"], "2031-11-26")
                self.assertEqual([p["name"] for p in result["rows"]], ["B" if choice=="Outside Europe" else "A"])
        self.assertEqual(self.query(**reading, options=europe)["rows"][0]["goals"], 0)
        self.assertEqual(self.query(**reading, view="Filters", options=europe)["choices"]["league"], ["First"])
        # Once available the catalogue stays pinned until the next publication.
        self.query(**reading, view="Sync", leagueGroups={**groups, "8":dict(groups["8"],europe=True)})
        self.assertEqual(self.query(**reading, options=europe)["count"], 1)
        self.query(view="Publish", date="2031-12-03")
        self.assertEqual(self.query(date="2031-12-03", options=europe)["count"], 2)
        writer = CheckpointWriter()
        self.addCleanup(writer.executor.shutdown)
        writer.submit(self.scout, dict(snapshot=str(path), identity=newer, count=5))
        writer.last.result()
        restore()
        self.assertEqual(self.query(**reading, options=europe)["count"], 2)
        self.assertEqual(self.scout.division_names[7], "First")
        self.assertEqual(self.query(**reading, options=dict(europe,leagueGroup="Playable leagues"))["rows"][0]["goals"], 7)

    def test_gender_uses_squad_and_isolates_scores_reports_and_suggestions(self):
        self.assertEqual([p["name"] for p in self.query()["rows"]],["A","B"])
        opts=dict(self.opts,gender="Women",compare=["1","4"],percentiles=True,columns=["goals_p90"])
        rows=self.query(options=opts)["rows"]
        self.assertEqual([p["score"] for p in rows],[25,75,None])
        self.assertEqual([p["percentiles"]["goals_p90"] for p in rows],[25,75,None])
        self.assertEqual(self.query(squad=["3"])["managedGender"],"Women")
        self.assertEqual(self.query(view="Suggest",text="A",options=opts)["suggestions"],[])
        detail=self.query(view="Compare",image="3",options=dict(opts,gender="Men"))
        self.assertEqual(detail["player"]["score"],25)
        self.assertEqual(detail["positionCount"],2)
        self.assertEqual([p["name"] for p in detail["compare"]],["D"])
        self.assertNotIn("1",detail["candidates"])
        self.assertEqual(self.query(group="Shortlist",options=dict(opts,shortlist=["2","3"]))["count"],1)
        self.assertEqual(self.query(group="ST",options=opts)["count"],3)

    def test_groups_do_not_cross_gender_or_include_lower_tiers(self):
        for choice,count in [("Top 5 leagues",1),("Europe",2),("Current league",1),("Playable leagues",1)]:
            data=self.query(options=dict(self.opts,leagueGroup=choice))
            self.assertEqual(data["count"],count)
            self.assertEqual(data["rows"][0]["name"],"A")
        self.assertEqual(self.query(view="Scatter")["x"],"minutes")
        self.assertEqual(charts_for("Shortlist")[0]["x"],"minutes")
        self.assertEqual(self.query(options=dict(self.opts,competition="Cup"))["rows"],[])

    def test_cache_reuse_and_live_change(self):
        self.query()
        self.query(options=dict(self.opts,gender="Women"))
        self.assertEqual(self.query()["rows"][0]["score"],25)
        self.query(view="Sync",changes={"1":{"Index":1,"Minutes":990,"OverallGoals":4}})
        self.assertEqual(self.query()["rows"][0]["score"],75)

    def test_split_missing_zero_and_nonzero(self):
        from scouting.competition_data import pack,Table
        path=self.scout.folder/"split"
        pack(path,{str(i):dict(minutes=90,goals=value) for i,value in enumerate((None,0,2))})
        data=Table(path)
        rows=[data.row(str(i)) for i in range(3)]
        self.assertEqual(data.row("missing"),{})
        self.assertEqual([p["goals_p90"] for p in rows],[None,0,2])
        self.assertTrue(all(p["avg_rating"] is None for p in rows))
        pool=Pool(rows,"ST",self.opts)
        self.assertEqual([pool.score(p) for p in rows],[None,25,75])

    def test_large_chart_shortcut_keeps_table_scores(self):
        self.query(view="Sync",changes={"1":{"Index":1,"OverallGoals":0,"OverallAssists":1,
                                                "Minutes":1100,"ExpectedGoals":0}})
        graph=self.query(view="Scatter",options={})
        table=self.query(options={})
        plot={p[2]:p[5] for p in graph["points"]}
        for row in table["rows"]:
            self.assertEqual(row["score"],plot.get(row["img_id"]))

    def test_disk_write_uses_data_from_before_next_match(self):
        import threading
        from scouting.live_scout import CheckpointWriter
        writer=CheckpointWriter()
        self.addCleanup(writer.executor.shutdown)
        release=threading.Event()
        writer.executor.submit(release.wait,5)
        path=self.scout.folder/"cache.gz"
        key="2026|665|2031-11-26/GameDate { Data1 = 112, Type = FmdateSiDate }|1=1"
        response=writer.submit(self.scout,dict(identity=key,snapshot=str(path),count=5))
        self.assertTrue(response["queued"])
        self.query(view="Sync",changes={"1":{"Index":1,"Minutes":990,"OverallGoals":4}})
        release.set()
        writer.last.result(timeout=5)
        snapshot=Scout(self.scout.folder)
        self.assertTrue(snapshot.restore(path,key))
        self.assertEqual(snapshot.live["1"]["metrics"]["goals"],0)
        self.assertEqual(self.scout.live["1"]["metrics"]["goals"],4)

    def test_competition_replaces_overall_and_rejects_future_archive(self):
        import gzip
        from scouting.competition_data import location,pack
        self.query()
        s=self.scout
        s.has_archive=True
        s.meta.update(save_path="career.fm",save_mtime=42,in_game_date="2031-11-26")
        s.squad={"1","2","3"}
        folder=location(s.path,s.meta)
        folder.mkdir(parents=True)
        with gzip.open(folder/"gender.gz","wt") as stream:
            stream.write('{"1":"Men","2":"Men","3":"Women"}')
        pack(folder/"cup",{"1":dict(minutes=90,goals=2),"2":dict(minutes=90,goals=0)})
        with patch.object(s,"load"):
            req=dict(squad=["1","2","3"],options=dict(self.opts,competition="Cup"))
            cup=self.query(**req)
            self.assertEqual([(p["goals"],p["score"]) for p in cup["rows"]],[(2,75),(0,25)])
            self.assertEqual(cup["rows"][0]["source"],"Cup · 2031-11-26")
            self.assertEqual(self.query()["rows"][0]["goals"],0)
            self.assertIn("error",self.query(**req,date="2031-11-25"))

    def test_role_stays_with_position_for_dual_position_players(self):
        changes={"1":dict(BestPositionShortString="DM",NaturalPositionShortString="DM, M (C)",
                          Minutes=1235,ProgressivePasses=46,PassCompleted=610,PassAttempts=720,TackleCompleted=15)}
        self.query(view="Sync",changes=changes)
        for role,pos in (("Controller","CM"),("Box-to-Box","CM"),("Destroyer","DM"),("Deep Playmaker","DM")):
            for view in ("Report","Statistics","Compare"):
                report=self.query(view=view,image="1",options=dict(role=role))
                self.assertEqual(report["activeRole"],role)
                self.assertEqual(report["player"]["group"],pos)
                self.assertEqual(report["player"]["score"],report["roles"][role])
        other=self.query(view="Report",position="DM",image="1",options=dict(role="Controller"))
        self.assertEqual(other["activeRole"],"Overall")

    def test_tiers_use_division_order_and_promotion_links(self):
        groups=dict(self.scout.league_groups)
        groups["First"].update(level=1,id=0)
        groups["Second"].update(level=2,id=2)
        groups["Other half"]=dict(nation="England",europe=True,up=0)
        groups["Third"]=dict(nation="England",europe=True,level=3,id=3,up=2)
        groups["Dutch"]=dict(nation="Netherlands",europe=True,level=2)
        groups["Brazil"]=dict(nation="Brazil",europe=False,level=2)
        self.query(leagueGroups=groups,leagues={"Third":[2,300]})
        for name,expected in [
                ("Europe · top 5",{"First"}),("Europe · top divisions",{"First"}),
                ("Top 5 · second divisions",{"Second","Other half"}),
                ("Top 5 · divisions 1 + 2",{"First","Second","Other half"}),
                ("Europe · second divisions",{"Second","Other half","Dutch"}),
                ("Current nation",{"First","Second","Other half","Third"}),("Outside Europe",{"Brazil"})]:
            self.assertEqual(self.scout.league_scope(name),expected)
        self.assertEqual(self.query(options=dict(leagueGroup="Europe · second divisions"))["count"],1)

    def test_league_and_club_menus_follow_scope_and_gender(self):
        self.query(view="Sync",changes={str(i):{"Club.ShortName":name} for i,name in enumerate(("Hull","City","Reds"),1)})
        catalog=self.query(view="Filters",options=dict(leagueGroup="Europe · top 5"))
        self.assertEqual(catalog["choices"]["league"],["First"])
        self.assertEqual(catalog["clubsByLeague"],{"First":["Hull"]})
        self.assertIn("England",catalog["leagueInfo"]["First"])
        self.assertEqual(self.query(view="Filters",options=dict(gender="Women"))["choices"]["club"],["Reds"])
        opts=dict(club=["City","Hull"],leagueGroup="Current league",reconcileClubs=True)
        self.assertEqual(self.query(options=opts)["selectedClubs"],["Hull"])
        self.assertEqual(self.query(options=dict(club=["Hull"],league=["Second"]))["count"],0)
        self.assertEqual(self.query(options=dict(club=["Hull"],league=["First"]))["count"],1)

    def test_numeric_and_position_filters_preserve_missing_and_zero(self):
        self.query(view="Sync",changes={"1":{"BestPositionShortString":"DM","NaturalPositionShortString":"DM, M (C)"}})
        opts=dict(bounds={"goals":[0,0]},positions=["M (C)"])
        self.assertEqual(self.query(options=opts)["count"],1)
        self.assertEqual(self.query(options=dict(bounds={"goals":[2,None]}))["count"],1)
        self.assertEqual(self.query(options=dict(gender="Women",bounds={"goals":[0,10]}))["count"],2)
        self.assertEqual(self.query(options=dict(bounds={"avg_rating":[0,None]}))["count"],0)

    def test_projection_active_score_home_away_missing_and_aliases(self):
        self.query()
        s=self.scout
        s.compatible=True
        s.leagues={"First":7100,"Second licensed":5100}
        s.meta.update(club_reputation=8600,club_league="First")
        for i in ("2","6","7"):
            s.players[i]=dict(league="Second licensed",club_img_id=i)
            s.live[i]=dict(s.live["2"],league="Second",club_img_id=i,img_id=i)
        s.match_leagues()
        self.assertEqual(s.archive_league("Second"),"Second licensed")
        pool=s.pool("ST",self.opts)
        p=dict(league="First",minutes=1200,score_overall=75.5,avg_rating=7.25,npxg_xa_p90=0)
        s.project(p,"ST",pool,{})
        self.assertEqual([p[k] for k in ("proj_league_score","proj_league_delta","proj_avg_rating","proj_npxg_xa_p90")],
                         [75.5,0,7.25,0])
        s.project(p,"ST",pool,dict(target="Second"))
        self.assertNotEqual(p["proj_league_score"],75.5)
        self.assertEqual(p["proj_npxg_xa_p90"],0)
        before=p["proj_league_score"]
        s.meta["club_reputation"]=4000
        p.update(npxg_xa_p90=None,avg_rating=None)
        s.project(p,"ST",pool,dict(target="Second"))
        self.assertEqual(p["proj_league_score"],before)
        self.assertIsNone(p["proj_npxg_xa_p90"])
        self.assertIsNone(p["proj_avg_rating"])
        s.project(p,"ST",pool,dict(target="Unknown"))
        self.assertIsNone(p["proj_league_score"])
        s.gender="Women"
        s.project(p,"ST",pool,{})
        self.assertIsNone(p["proj_league_score"])

    def test_same_named_divisions_and_live_profile_updates_stay_separate(self):
        # A cached player has a club index but no division ID until migration.
        self.query(view="Sync",changes={"1":{"Club.ShortName":"Hull","Division.Name":"Premier League"},
                                        "2":{"Club.ShortName":"Noah","Division.Name":"Premier League"}})
        groups={"7":dict(name="Premier League",id=7,nation="England",europe=True,level=1,playable=True,clubs=[1]),
                "23":dict(name="Premier League",id=23,nation="Armenia",europe=True,level=1,clubs=[2])}
        catalog=self.query(view="Filters",leagueGroups=groups,leagues={"7":[2,190],"23":[1,70]})
        self.assertEqual(catalog["clubsByLeague"]["Premier League"],["Hull"])
        self.assertEqual(catalog["clubsByLeague"]["Premier League · Armenia"],["Noah"])
        self.assertEqual(self.query(options=dict(leagueGroup="Current league"))["count"],1)
        self.query(view="Sync",changes={"2":{"Division.Name":"Premier League","DivisionIndex":23}})
        self.assertEqual(self.query(view="Report",image="2")["player"]["league"],"Premier League · Armenia")
        self.assertEqual(self.query(options=dict(leagueGroup="Europe · top 5"))["count"],1)
        self.query(view="Sync",changes={"2":{"Division.Name":"Premier League","DivisionIndex":7}})
        self.assertEqual(self.query(options=dict(leagueGroup="Current league"))["count"],2)

    def test_projection_table_matches_report_and_reuses_role_distribution(self):
        self.query()
        s=self.scout
        s.leagues={"First":7100,"Second":5100}
        s.meta.update(club_reputation=8600,club_league="First")
        s.players={i:dict(club_img_id="665",league=row["league"]) for i,row in s.live.items()}
        opts=dict(self.opts,sort="proj_league_score",target="Second")
        with patch.object(s,"load"):
            req=dict(squad=["1","2","3"],options=opts)
            rows=self.query(**req)["rows"]
            original=next(p for p in rows if p["img_id"]=="1")
            profile=self.query(view="Report",image="1",**req)["player"]
            self.assertIsNotNone(original["proj_league_score"])
            self.assertEqual(original["proj_league_score"],profile["proj_league_score"])
            anchors=s.pool("ST",opts).anchors
            self.query(view="Report",image="2",squad=req["squad"],options=dict(opts,target="First"))
            self.assertIs(anchors,s.pool("ST",opts).anchors)

    def test_counts_ignore_only_open_facet_and_keep_gender(self):
        opts=dict(countFacet="league",league=["First"],bounds={"minutes":[900,None]})
        result=self.query(view="Filters",options=opts)
        self.assertEqual(result["facetCounts"],{"First":1,"Second":1})
        result=self.query(view="Filters",options=dict(opts,search="B"))
        self.assertEqual(result["facetCounts"],{"Second":1})
        self.assertEqual(self.query(options=dict(exclude=True))["count"],1)
        self.assertEqual(self.query(options=dict(roster=True,rosterPosition="GK"))["count"],0)

    def test_include_squad_keeps_location_and_minimum_sample(self):
        opts=dict(include=True,bounds={"minutes":[900,None]})
        for group in ("Search","ST"):
            result=self.query(group=group,options=dict(opts,league=["Second"]))
            self.assertEqual([p["name"] for p in result["rows"]],["B"])
            self.assertEqual(self.query(group=group,options=dict(opts,leagueGroup="Outside Europe"))["count"],0)
        self.assertEqual(self.query(options=dict(opts,league=["Second"],search="A"))["count"],0)
        for minutes,expected in ((299,0),(300,1)):
            self.query(view="Sync",changes={"1":dict(Minutes=minutes,OverallGoals=0)})
            self.assertEqual(self.query(options=dict(opts,search="A"))["count"],expected)
            self.assertEqual(self.query(options=opts)["count"],1+expected)
            self.assertEqual(self.query(group="ST",options=opts)["count"],1+expected)

    def test_hover_and_position_radar(self):
        result=self.query(view="Point",point="1")
        self.assertTrue(result["ack"])
        self.assertEqual(result["player"]["goals"],0)
        result=self.query(view="Report",image="1",options=dict(self.opts,positionRadar=True))
        self.assertGreater(len(result["axes"]),1)
        self.assertEqual(len(result["axes"]),len(result["series"][0]))

    def test_prior_seasons_and_history_alignment(self):
        import json
        scout=self.scout
        self.query()
        scout.has_archive=scout.compatible=True
        scout.seasons=["2030-31"]
        scout.history={"fields":["season","goals"],"by_uid":{"11":[["2029-30",0]],"12":[["2030-31",0]]}}
        players=[dict(img_id=str(i),uid=str(i+10),goals=i,minutes=900,league=str(i)) for i in (1,2)]
        folder=scout.folder/"2030-31"/"data"
        folder.mkdir(parents=True)
        (folder/"ST.json").write_text(json.dumps({"players":players}))
        data=scout.progression(players,"ST",dict(weights={"goals":1}))
        self.assertEqual([row.get("goals") for row in data["history"]],[1,1,0])
        self.assertEqual([row.get("goals") for row in data["comparisonHistory"]],[2,2,None])
        self.assertEqual(data["comparisonHistory"][1]["score"],75)
        self.assertNotIn("score",data["history"][2])
        scoped=scout.progression(players,"ST",dict(weights={"goals":1},_peerLeagues=frozenset({"1"})))
        self.assertEqual(scoped["comparisonHistory"][1]["score"],50)
        self.assertEqual(scoped["history"][1]["goals"],1)

    def test_shrink_rates_adjusts_reference_values_too(self):
        rows=[dict(minutes=90,goals_p90=0),dict(minutes=3600,goals_p90=.1),dict(minutes=3600,goals_p90=1)]
        pool=Pool(rows,"ST",dict(shrink=True,weights={"goals_p90":1}))
        self.assertEqual(pool.score(rows[0]),50)
        self.assertEqual(pool.score(rows[1]),17)
        self.assertEqual(pool.score(rows[2]),83)

    @patch("scouting.live_scout.subprocess.Popen")
    def test_archive_update_is_background_and_single_flight(self,child):
        from scouting.live_scout import mb
        name="Archive test.fm"
        save={"name":name,"path":str(mb.DEFAULT_GAMES_DIR/name),"mtime":1}
        child.return_value.poll.return_value=None
        with patch.object(mb,"list_fm_saves",return_value=[save]):
            first=self.query(export="archive:"+name)
            self.assertTrue(first["building"])
            self.assertEqual(self.query(export="archive:"+name)["count"],2)
            child.assert_called_once()
            child.return_value.poll.return_value=0
            self.assertIn(name,self.query()["file"])
            self.assertNotIn("building",self.query())
