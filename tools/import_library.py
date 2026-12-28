"""Create a local RoadRadio catalog from the two supported public Bilibili collections."""
import argparse
import json
import re
from pathlib import Path
from urllib.request import Request, urlopen

ALBUMS = (("BV1U14y1K7hy", "王力宏"), ("BV1fx411N7bU", "周杰伦"))


def pages_for(bv):
    req = Request("https://api.bilibili.com/x/web-interface/view?bvid=" + bv,
                  headers={"User-Agent": "RoadRadio/1.0 (Windows; metadata only)",
                           "Referer": "https://www.bilibili.com/video/" + bv + "/"})
    with urlopen(req, timeout=15) as response:
        result = json.load(response)
    if result["code"] != 0:
        raise RuntimeError(f"{bv}: {result.get('message')}")
    if result["data"]["bvid"] != bv:
        raise ValueError("Unexpected collection")
    return result["data"]["pages"]


def build_catalog(source=pages_for):
    tracks = []
    for bv, artist in ALBUMS:
        pages = source(bv)
        if not pages:
            raise ValueError(f"No pages for {bv}")
        for expected, page in enumerate(pages, 1):
            index = int(page["page"])
            part = page["part"].strip()
            duration = int(page["duration"])
            if index != expected or duration <= 0 or not part:
                raise ValueError(f"Invalid page in {bv} at P{index}")
            name = re.split(r"【|（|\(| 官方| 正式| 广告| 电影版", part)[0].strip() or part
            tracks.append(dict(Bv=bv, Page=index, Part=part, Name=name,
                               Artist=artist, Seconds=duration,
                               Key=f"{bv}_P{index:03d}", Cover=""))
    return tracks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=Path("dist"))
    out = parser.parse_args().out
    out.mkdir(parents=True, exist_ok=True)
    target = out / "tracks.json"
    if target.exists():
        parser.error("Use a new --out directory to avoid overwriting customized tracks.json")
    tracks = build_catalog()
    for directory in ("歌词", "封面"):
        (out/directory).mkdir(exist_ok=True)
    with target.open("x", encoding="utf-8") as stream:
        json.dump(tracks, stream, ensure_ascii=False, indent=2)
    print(f"Created {target} ({len(tracks)} pages)")


if __name__ == "__main__":
    main()
