"""Optional search for time-tagged lyrics and album art. No audio downloads."""
import argparse
import json
import re
import time
import unicodedata
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode, urlsplit
from urllib.request import Request, urlopen


def get(url, *, image=False):
    time.sleep(1.2)
    req = Request(url, headers={"User-Agent": "RoadRadio/1.0 (Windows lyrics client)"})
    with urlopen(req, timeout=15) as response:
        data = response.read(5_000_001)
        if len(data) > 5_000_000:
            raise ValueError("Response too large")
        if not image:
            return json.loads(data)
        if not data.startswith(b"\xff\xd8\xff"):
            raise ValueError("Expected a JPEG")
        return data


def norm(value):
    return re.sub(r"[\W_]+", "", unicodedata.normalize("NFKC", value or "").casefold())


def matches(t, r):
    aliases = {"周杰伦": ("周杰伦", "周杰倫", "Jay Chou"),
               "王力宏": ("王力宏", "Leehom Wang", "Wang Leehom")}
    return (norm(r.get("trackName")) == norm(t["Name"]) and
            norm(r.get("artistName")) in {norm(s) for s in aliases[t["Artist"]]})


def lyric(t, dest):
    if dest.exists():
        return
    query = urlencode({"track_name": t["Name"], "artist_name": t["Artist"]})
    results = get("https://lrclib.net/api/search?" + query)
    candidates = [r for r in results if matches(t, r) and r.get("duration")
                  and re.search(r"\[\d+:\d\d", r.get("syncedLyrics") or "")]
    if not candidates:
        return
    best = min(candidates, key=lambda r: abs(r["duration"] - t["Seconds"]))
    diff = abs(best["duration"] - t["Seconds"])
    if diff > 45:
        return
    with dest.open("x", encoding="utf-8") as f:
        f.write(best["syncedLyrics"])
    t["Check"] = diff > 8
    t["LyricsSource"] = "https://lrclib.net/api/get/" + str(best["id"])


def artwork(t, folder):
    if t.get("Cover"):
        return
    query = urlencode({"term": t["Artist"].replace("伦","倫")+" "+t["Name"], "country": "tw",
                       "entity": "song", "limit": 15})
    results = get("https://itunes.apple.com/search?" + query)["results"]
    for item in results:
        if not matches(t, item):
            continue
        url = item.get("artworkUrl100") or ""
        parsed = urlsplit(url)
        if parsed.scheme != "https" or not (parsed.hostname or "").endswith(".mzstatic.com"):
            continue
        name = "album-" + str(int(item["collectionId"])) + ".jpg"
        if not (folder/name).exists():
            data = get(url.replace("100x100bb", "600x600bb"), image=True)
            with (folder/name).open("xb") as f:
                f.write(data)
        t["Cover"] = name
        t["CoverSource"] = item.get("trackViewUrl")
        return


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=Path("dist"))
    parser.add_argument("--lyrics", action="store_true")
    parser.add_argument("--covers", action="store_true")
    parser.add_argument("--key", help="Only process this track key")
    args = parser.parse_args()
    if not (args.lyrics or args.covers):
        parser.error("Choose --lyrics and/or --covers")
    file = args.out/"tracks.json"
    tracks = json.loads(file.read_text(encoding="utf-8-sig"))
    if args.key and not any(t["Key"] == args.key for t in tracks):
        parser.error("Unknown key")
    for directory in ("歌词", "封面"):
        (args.out/directory).mkdir(exist_ok=True)
    for t in tracks:
        key = t["Key"]
        if not re.fullmatch(r"BV[A-Za-z0-9]{10}_P[0-9]{3,}", key):
            raise ValueError("Invalid page key")
        if args.key and key != args.key:
            continue
        for enabled, action, path in ((args.lyrics, lyric, args.out/"歌词"/(key+".lrc")),
                                      (args.covers, artwork, args.out/"封面")):
            if not enabled:
                continue
            old = dict(t)
            try:
                action(t, path)
            except HTTPError as e:
                if e.code in (403, 429):
                    raise
                print(key, action.__name__, "HTTP", e.code)
            except (OSError, ValueError) as e:
                print(key, action.__name__, e)
            if old != t:
                tmp = file.with_suffix(".tmp")
                tmp.write_text(json.dumps(tracks, ensure_ascii=False, indent=2), encoding="utf-8")
                tmp.replace(file)
                print(key, action.__name__, "saved", flush=True)


if __name__ == "__main__":
    main()
