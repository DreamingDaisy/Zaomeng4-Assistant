"""Build and verify the nine offline comparison sheets using the shipped catalogs.

Run --refresh with a successful checks output to refresh labels, routes and
reward rows. The packager calls verified_tables without writing source files.
"""
import argparse
import csv
import io
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

TOOLS = Path(__file__).resolve().parent
PROJECT = TOOLS.parent
DATA = PROJECT / "src/DreamAssistant.Core/Data"
BACKEND = PROJECT / "backend"
TITLES = {
    "功能370项对照": 370, "日常76字段对照": 76, "日常193组路线对照": 193,
    "主线66关核对": 66, "罗汉堂27关核对": 27, "179项任务奖励对照": 179,
    "193项悬赏奖励对照": 193, "商城97档商品核对": 97, "317件打造属性对照": 317,
}


def checked_object(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate JSON key")
    return result


def read(name, folder=DATA):
    return json.loads((folder / (name + ".json")).read_text("utf-8-sig"),
                      object_pairs_hook=checked_object)


def require(condition, name):
    if not condition:
        raise ValueError("Comparison report mismatch: " + str(name))


def rows_from(data):
    reader = csv.DictReader(io.StringIO(data.decode("utf-8-sig"), newline=""))
    result = list(reader)
    require(result and len(set(reader.fieldnames)) == len(reader.fieldnames) and
            all(None not in row and None not in row.values() for row in result), "CSV shape")
    return result


def encode(rows):
    buf = io.StringIO(newline="")
    csv.writer(buf).writerows(rows)
    return buf.getvalue().encode("utf-8-sig")


def indexed(rows, column, expected=None):
    result = {str(row[column]): row for row in rows}
    require(len(result) == len(rows) and "" not in result, column + " duplicates")
    if expected is not None:
        require(result.keys() == set(map(str, expected)), column + " coverage")
    return result


def reward_table(wanted):
    groups = {"3": "normal", "4": "shenyu"} if wanted else {"1": "side", "2": "daily"}
    data = read("wanted-rewards" if wanted else "quest-rewards")
    tasks = indexed([t for t in read("daily-config-tasktype", BACKEND) if t["taskClass"] in groups],
                    "id", data)
    rows = [["悬赏编号" if wanted else "任务编号", "名称", "分组", "奖励编号", "配置灵魂", "配置经验",
             "物品与装备", "主地点", "其他候选地点", "地点用途"]]
    for key in sorted(data, key=int):
        r, t = data[key], tasks[key]
        loc = r["Locations"]
        expected = [t["dungeonId"]] + [v for v in (t.get("dungeonIds") or "").split(";") if v]
        require(r["TaskName"] == t["name"] and r["Group"] == groups[t["taskClass"]] and
                {t[f"rewardId{i}"] for i in range(1, 8)} == {str(r["RewardId"])} and
                str(r["DungeonId"]) == t["dungeonId"] and
                [str(v["Id"]) for v in loc] == list(dict.fromkeys(expected)), key)
        goods = "、".join(f"{g['Name']} #{g['Id']}" + (f" × {g['Count']}" if g["Count"] else "（装备）")
                        for g in r["Items"])
        spots = [f"{v['Name']} #{v['Id']}" for v in loc]
        manual = not wanted and t["taskType"] not in ("0", "1", "3", "9", "10")
        rows.append([key, r["TaskName"], r["Group"], r["RewardId"], r["Souls"], r["Experience"],
                     goods, spots[0], "、".join(spots[1:]), "手动目标，地点仅供参考" if manual else "按主地点配置"])
    return encode(rows)


def field_table(catalog):
    # Full template before calendar filtering. The extra weekend control has
    # its own ID and is inserted immediately before the arena in the app.
    tasks = sorted(catalog["tasks"], key=lambda t: t["originalOrder"])
    tasks.insert(next(i for i, t in enumerate(tasks) if t["id"] == "RCP-002"),
                 {"id": "BTN-370062323", "name": "周末双倍加成", "fields": [
                     {"key": "enabled", "originalControlId": 372553732, "initialValue": False, "options": []}]})
    rows = [["模板顺序", "方案项", "任务", "字段", "控件编号", "程序默认值", "现行选项编号及文字"]]
    for pos, t in enumerate(tasks, 1):
        for f in t["fields"]:
            labels = " | ".join(f"{o['index']}={o['text']}" for o in f["options"])
            rows.append([pos, t["id"], t["name"], f["key"], f["originalControlId"], int(f["initialValue"]), labels])
    require(len({r[4] for r in rows[1:]}) == len(rows)-1, "field IDs")
    return encode(rows)


def generated():
    with TemporaryDirectory() as td:
        routes = Path(td) / "routes.csv"
        subprocess.run([sys.executable, "-B", TOOLS / "report_daily_routes.py", routes],
                       check=True, stdout=subprocess.PIPE)
        return {"日常193组路线对照": routes.read_bytes(), "日常76字段对照": field_table(read("catalog")),
                "179项任务奖励对照": reward_table(False), "193项悬赏奖励对照": reward_table(True)}


def source(folder, title):
    return folder / ("造梦行囊_" + title + ".csv")


def refresh(folder, checks):
    data = generated()
    defaults = read("quick-daily-defaults", checks)["tasks"]
    fields = rows_from(data["日常76字段对照"])
    ordered = list(dict.fromkeys(r["方案项"] for r in fields))
    require(ordered == [t["definitionId"] for t in defaults], "template order")
    for r in fields:
        t = defaults[int(r["模板顺序"]) - 1]
        value = t["enabled"] if r["字段"] == "enabled" else t["values"][r["字段"]]
        require(str(int(value)) == r["程序默认值"], "template default " + r["控件编号"])
    with TemporaryDirectory() as td:
        output = Path(td) / "controls.csv"
        subprocess.run([sys.executable, "-B", TOOLS / "compare_catalog.py",
                        source(folder, "功能369项对照"), checks, output], check=True)
        data["功能370项对照"] = output.read_bytes()
    for title, content in data.items():
        source(folder, title).write_bytes(content)


def verified_tables(folder):
    data = {t: source(folder, t).read_bytes() for t in TITLES}
    tables = {t: rows_from(b) for t, b in data.items()}
    for title, expected in TITLES.items():
        require(len(tables[title]) == expected, title)
    cleanup = (DATA.parent / "UpdatePackage.cs").read_text("utf8")
    for title in ("日常76字段对照", "主线66关核对", "179项任务奖励对照", "193项悬赏奖励对照", "功能370项对照",
                  "317件打造属性对照"):
        digest = hashlib.sha256(data[title]).hexdigest().upper()
        require(f'"{title}", "{digest}"' in cleanup, "upgrade fingerprint " + title)
    for title, computed in generated().items():
        require(tables[title] == rows_from(computed), title)

    buttons = indexed(read("catalog")["buttons"], "originalControlId")
    controls = indexed(tables["功能370项对照"], "目录编号", buttons)
    for key, row in controls.items():
        require(row["当前名称"] == buttons[key]["name"] and row["控件名"] == buttons[key]["originalName"]
                and all(row[k] for k in ("所在页面", "打开位置", "操作说明", "验证范围")), key)
    previews = read("mainline-previews")
    links = read("mainline-links")
    maps = indexed(read("mainline-execution-maps", BACKEND), "mapId", previews)
    main = indexed(tables["主线66关核对"], "主线编号", maps)
    for key, row in main.items():
        v, m = previews[key], maps[key]
        require(row["配置名称"] == row["本地执行名称"] == v["Name"] == m["name"] and
                row["独立按钮"] == str(v["Control"]) == str(m["controlId"]) and
                row["独立按钮"] in buttons and row["BOSS"] == v["Boss"] and
                row["配置副本奖励（非实得）"] == v["Reward"] and
                row["关联区域（不代表必经）"] == links.get(key, ""), key)
    require(main["66"]["配置前置"] == "1051" and main["66"]["配置后续"] == "1053", "map 66")
    rohan = indexed(read("rohan-execution-maps", BACKEND), "mapId")
    for key, row in indexed(tables["罗汉堂27关核对"], "关卡编号", rohan).items():
        r = rohan[key]
        require(row["实际关卡"] == r["name"] and row["独立入口"] == str(r["controlId"])
                and row["共用入口"] == str(r["preEntryId"]) and row["共用每日次数"] == str(r["quotaLimit"]), key)

    craft = read("crafting-recipes")
    names = read("drop-item-names", BACKEND)
    inventory = read("inventory-catalog", BACKEND)
    require(craft["syncSha256"] == inventory["syncSha256"] == names["syncSha256"], "crafting source")
    recipes = indexed([r for r in craft["recipes"] if r["kind"] == "equipment"],
                      "resultItemId", read("gear-limits"))
    for key, row in indexed(tables["317件打造属性对照"], "装备编号", recipes).items():
        require(row["制作书编号"] == str(recipes[key]["id"]) and
                row["名称"] == recipes[key]["name"] == inventory["equipment"][key][0] == names["items"][key], key)
        for ingredient in recipes[key]["variants"][0]["requirements"]:
            prop = str(ingredient["itemId"])
            require(ingredient["name"] == inventory["items"][prop][0] == names["items"][prop], prop)
    shop = read("shop-preview")
    offers = indexed(shop["offers"], "id")
    currency = {"souls":"灵魂", "theme":"主题币", "mid-autumn":"月饼", "arena":"竞技币"}
    fields = {"名称":"name", "物品编号":"itemId", "每份件数":"quantity", "每份价格":"price",
              "配置限购":"purchaseLimit", "每周限购":"weeklyLimit", "上架时间":"startsAt", "下架时间":"endsAt"}
    for key, row in indexed(tables["商城97档商品核对"], "商品编号", offers).items():
        r = offers[key]
        require(all(row[h] == ("" if r[k] is None else str(r[k])) for h, k in fields.items())
                and row["配置关闭"] == ("是" if r["configuredClosed"] else "否")
                and row["配置日期"] == shop["sourceDate"] and row["货币"] == currency[r["shop"]], key)
    return data


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--refresh", type=Path, metavar="CHECKS")
    args = parser.parse_args()
    if args.refresh:
        refresh(args.folder, args.refresh)
    print(len(verified_tables(args.folder)), "reports verified")
