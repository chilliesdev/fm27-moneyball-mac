"""Build dated competition splits independently of the live FM reader."""
import gzip
import json
import struct
import os
from pathlib import Path
import sys
import tempfile

if __package__:
    from . import build_moneyball as mb
else:
    import build_moneyball as mb

KINDS = {"League":"league", "Cup":"cup", "Continental":"continental",
         "International":"international", "Non-competitive":"non_competitive"}


def identity(meta):
    return [meta.get(k) for k in ("save_path","save_mtime","in_game_date","club_img_id")]


def location(folder, meta):
    import hashlib
    key = hashlib.sha256(json.dumps(identity(meta)).encode()).hexdigest()[:20]
    return folder / ("splits-v2-" + key)


def metrics(raw):
    result = mb._compute_metrics(raw)
    if not raw.get("_rating_apps"):
        result["avg_rating"] = None
    return result


def pack(path, group):
    # Calculate rates once, outside the query process. A bit mask keeps
    # unavailable fields distinct from every numeric value, including zero.
    fields = list(metrics({}))
    mask_size = (len(fields)+7)//8
    numbers = struct.Struct("<"+"d"*len(fields))
    with path.open("wb") as stream:
        stream.write(json.dumps([fields,list(group)]).encode()+b"\n")
        for raw in group.values():
            row = metrics(raw)
            values = [row.get(k) for k in fields]
            mask = sum(1<<i for i,v in enumerate(values) if v is not None)
            stream.write(mask.to_bytes(mask_size,"little"))
            stream.write(numbers.pack(*(v if v is not None else 0 for v in values)))


class Table:
    def __init__(self,path):
        with path.open("rb") as stream:
            self.fields, ids = json.loads(stream.readline())
            self.data = stream.read()
        self.mask_size=(len(self.fields)+7)//8
        self.numbers=struct.Struct("<"+"d"*len(self.fields))
        self.stride=self.mask_size+self.numbers.size
        if len(self.data)!=self.stride*len(ids):
            raise ValueError("Incomplete competition data")
        self.offset={image:i*self.stride for i,image in enumerate(ids)}
        self.minute=self.fields.index("minutes")

    def minutes(self,image):
        pos=self.offset.get(image)
        if pos is not None and self.data[pos+self.minute//8] & (1<<(self.minute%8)):
            return struct.unpack_from("<d",self.data,pos+self.mask_size+self.minute*8)[0]
        return None

    def row(self,image):
        pos=self.offset.get(image)
        if pos is None:
            return {}
        end=pos+self.mask_size
        mask=int.from_bytes(self.data[pos:end],"little")
        values=self.numbers.unpack_from(self.data,end)
        return mb.clear_undefined_ratios({k: (values[i] if mask & (1<<i) else None)
                                          for i, k in enumerate(self.fields)})


def build(folder):
    import fmsave
    meta = json.loads((folder / "meta.json").read_text())
    path = Path(meta["save_path"])
    target = location(folder, meta)
    if target.exists():
        return
    if path.stat().st_mtime != meta["save_mtime"]:
        raise ValueError("Archive source changed")
    with fmsave.open(path) as save:
        if save.info.game_date.isoformat() != meta["in_game_date"]:
            raise ValueError("Archive date changed")
        with tempfile.TemporaryDirectory(dir=folder) as tmp:
            write_tables(Path(tmp), save.clubs(), save.players(), save.player_season_stats())
            if path.stat().st_mtime != meta["save_mtime"]:
                raise ValueError("Save changed during import")
            if not target.exists():
                os.rename(tmp, target)


def write_tables(folder, clubs, players, season_stats):
    clubs = {c.uid:getattr(c.gender,"raw",None) for c in clubs}
    ids, genders, duplicates, seen = {}, {}, set(), set()
    for p in players:
        if not p.unique_id:
            continue
        image = str(p.unique_id)
        if image in seen:
            duplicates.add(image)
        seen.add(image)
        ids[p.uid] = image
        gender = clubs.get(p.club_uid)
        if gender in (0,1):
            genders[image] = ("Men","Women")[gender]
    for image in duplicates:
        genders.pop(image,None)
    rows = {kind:{} for kind in KINDS.values()}
    for item in season_stats:
        image = ids.get(item.player_uid)
        if not image or image in duplicates or item.kind not in rows:
            continue
        group = rows[item.kind]
        bucket = group.setdefault(image, {"_rating_sum":0., "_rating_apps":0.})
        mb._accumulate_stat_row(bucket,item)
    def write(name, value):
        with gzip.open(folder/(name+".gz"), "wt", compresslevel=1) as stream:
            json.dump(value, stream, allow_nan=False, separators=(",",":"))
    write("gender", genders)
    for name, group in rows.items():
        pack(folder/name,group)


if __name__ == "__main__":
    try:
        os.nice(10)
    except OSError:
        pass
    build(Path(sys.argv[1]))
