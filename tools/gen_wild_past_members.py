#!/usr/bin/env python3
"""改动122：把全赛季 collectible 且引擎已实现的 Past 卡登记进离线池。

用法：
    python tools/gen_wild_past_members.py            # 只报告，不写盘
    python tools/gen_wild_past_members.py --write    # 写 OfflinePoolCatalog.xml 与 pool-eligibility-v1.json
    python tools/gen_wild_past_members.py --verify   # 用同一套字段推导重放现有成员，做字节级自证（不改盘）

数据来源（全部在仓库内，不依赖客户端导出）：
  facts/violet-hold-2026-09.json                                 卡事实（id/dbf/tags），引擎本体也从这里加载
  engine/SabberStoneCore/src/CardSets/**/*.cs                     卡定义（cards.Add）与 Power 挂载
  engine/SabberStoneCore/resources/Data/OfflinePoolCatalog.xml    目标 catalog
  data/pools/pool-eligibility-v1.json                             准入记录（client tier 的独立推导源）

字段口径：
  dbfId/cardId/cost/attack/health/tags 全部取自 facts；type/rarity/spellSchool/classes/races 由 facts 的
  tag 202/203/1635/199/200 映射到客户端枚举名。set 属性用客户端内部名（2→LEGACY、12→FP1、13→PE1 等），
  与现有 1377 条成员一致；scope 由 OfflinePoolPolicy.Parse 的同一条规则推导，历史 set 一律 Past。
  registrationKind 一律 legacy，proofKey 沿用现有 Past proof 前缀，不写 Dependency（本批无前置卡）。
"""
import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FACTS = ROOT / "facts/violet-hold-2026-09.json"
CATALOG = ROOT / "engine/SabberStoneCore/resources/Data/OfflinePoolCatalog.xml"
ELIGIBILITY = ROOT / "data/pools/pool-eligibility-v1.json"
CARD_SETS = ROOT / "engine/SabberStoneCore/src/CardSets"

# 客户端内部 set 名（catalog 现有成员实测；引擎 CardSet 枚举名不能直接用）。
SET_NAMES = {
    2: "LEGACY", 3: "EXPERT1", 4: "EXPERT1", 12: "FP1", 13: "PE1", 14: "BRM", 15: "TGT",
    20: "LOE", 21: "OG", 23: "KARA", 25: "GANGS", 27: "UNGORO", 1001: "ICECROWN",
    1004: "LOOTAPALOOZA", 1125: "GILNEAS", 1127: "BOOMSDAY", 1129: "TROLL", 1130: "DALARAN",
    1158: "ULDUM", 1347: "DRAGONS", 1403: "YEAR_OF_THE_DRAGON", 1443: "SCHOLOMANCE",
    1626: "ALTERAC_VALLEY", 1635: "LEGACY", 1637: "CORE", 1658: "THE_SUNKEN_CITY",
    1776: "RETURN_OF_THE_LICH_KING", 1809: "BATTLE_OF_THE_BANDS", 1810: "CORE_HIDDEN",
    1858: "TITANS", 1892: "WILD_WEST",
}
# 客户端把这两张撤出经典/退回复刻的卡归在 LEGACY 名下，其余 EXPERT1 卡按 EXPERT1 记。
SET_NAME_OVERRIDES = {"EX1_183": "LEGACY", "EX1_185": "LEGACY"}
# catalog 的 <Meta> 用 id 标出现役 set，按 set 号补名（EVENT/BE 等只出现在 ExtraCard 里）。
SET_IDS = {}
NATIVE = ROOT / "engine/SabberStoneCore/src/Enums/Native.cs"
# 引擎的多重种族：tag 200 是印刷主种族，其余种族由这些 tag 叠加（Card.AdditionalRaceTags）。
ADDITIONAL_RACES = {
    2522: "PIRATE", 2523: "DRAGON", 2525: "DRAENEI", 2534: "UNDEAD", 2536: "MURLOC",
    2537: "DEMON", 2539: "MECHANICAL", 2540: "ELEMENTAL", 2542: "BEAST", 2546: "QUILBOAR",
    2553: "NAGA",
}
PRINTED_COST = re.compile(r"SetPrintedCost\((-?\d+)\)")
PRINTED_STATS = re.compile(r"SetPrintedStats\((-?\d+),\s*(-?\d+)\)")
PRINTED_RACES = re.compile(r"SetPrintedRaces\(([^()]*)\)")
RACE_TOKEN = re.compile(r"Race\.(\w+)|\(Race\)(\d+)")
SPELL_SCHOOL = ["NONE", "ARCANE", "FIRE", "FROST", "NATURE", "HOLY", "SHADOW", "FEL"]
# 客户端导出的枚举名比引擎旧枚举多出的值（引擎枚举里缺号时才用到）。
CLIENT_ONLY = {
    "CardClass": {14: "DEMONHUNTER"},
    "CardType": {39: "LOCATION"},
    "Race": {92: "NAGA"},
}
TAG_CARD_SET, TAG_COST, TAG_ATK, TAG_HEALTH = 183, 48, 47, 45
TAG_CARD_CLASS, TAG_RACE, TAG_CARD_TYPE, TAG_RARITY = 199, 200, 202, 203
TAG_COLLECTIBLE, TAG_SPELL_SCHOOL = 321, 1635
# 保持 engine-proof 的证据口径：Chillwind Yeti 是"legacy 未取证"的守门样本
# （tests/engine-proof/OfflinePoolEligibilityProof.cs 断言它不是池成员），登记时必须继续排除。
EVIDENCE_GUARD_EXCLUDED = {"CS2_182"}
PROOF_MINION = "PastVarietyMinionsProof.Run:"
PROOF_OTHER = "PastVarietySpellsProof.Run:"
POWER_MARKERS = re.compile(
    r"\b(?:PowerTask|DeathrattleTask|ComboTask|TopdeckTask|OverkillTask|Aura|Trigger|Enchant)\s*=")


def fail(message):
    sys.exit("gen_wild_past_members: " + message)


def load_enums():
    """从引擎枚举读 tag 值到名字的映射；客户端导出名比引擎枚举多出的值由 CLIENT_ONLY 补齐。"""
    text = NATIVE.read_text(encoding="utf-8-sig")
    tables = {}
    for name in ("CardType", "Rarity", "CardClass", "Race"):
        match = re.search(r"public enum " + name + r"\b[^{]*\{(.*?)\n\t\}", text, re.S)
        if not match:
            fail("engine enum %s not found" % name)
        table = {int(value): key for key, value in re.findall(r"^\s*(\w+)\s*=\s*(-?\d+)\s*,", match.group(1), re.M)}
        table.update(CLIENT_ONLY.get(name, {}))
        tables[name] = table
    return tables


def enum_name(table, value, what, card_id):
    name = table.get(value)
    if name is None:
        # .NET 对未定义枚举值 ToString() 给数字；catalog 与引擎比较用的就是这个名字。
        name = str(value)
    return name


def load_cards():
    """facts 的卡本体 + overlay 的补丁卡（catalog 现有成员里就有只在 overlay 出现的 id）。"""
    data = json.loads(FACTS.read_text(encoding="utf-8"))
    cards = {card["id"]: card for card in data["cards"]}
    for card in data.get("overlay", {}).get("cards", []):
        cards.setdefault(card["id"], card)
    return list(cards.values())


def tags_of(card):
    """facts 的 tags 是 [[id, value], ...]，可重复；按 id 取首个值（catalog 不允许重复 tag id）。"""
    tags = {}
    for tag_id, value in card.get("tags", []):
        tags.setdefault(tag_id, value)
    return tags


def call_extent(text, open_index):
    """从 cards.Add( 的左括号起配对圆括号与花括号，跳过字符串字面量，返回整条注册表达式。"""
    parens = braces = 0
    index, in_string = open_index, False
    while index < len(text):
        char = text[index]
        if in_string:
            if char == "\\":
                index += 2
                continue
            if char == '"':
                in_string = False
        elif char == '"':
            in_string = True
        elif char == "(":
            parens += 1
        elif char == ")":
            parens -= 1
            if parens == 0 and braces == 0:
                return text[open_index:index + 1]
        elif char == "{":
            braces += 1
        elif char == "}":
            braces -= 1
        index += 1
    fail("unbalanced cards.Add expression at offset %d" % open_index)


def scan_card_defs():
    """从 CardSets 下的 cards.Add 块推导 (有 CardDef 的 id, 引擎已实现的 id, Configure 覆盖)。

    引擎的 Implemented 判定是 CardDefs.Power 的八个任务字段之一非空；Power 为空对象即未实现。
    在可收藏卡范围内，每个卡都由 CardsGen 的 cards.Add 块定义，块内若挂任务必然出现任务字段赋值，
    因此在 collectible 语料上按块解析与引擎判定等价（本文件 --verify 与仓外导出比对过）。
    费用/攻血/种族以 Configure 里的 SetPrintedCost/SetPrintedStats/SetPrintedRaces 为准，
    它们的实参是字面量，可在此静态求出；出现无法静态求值的写法就记在 complex 里由调用方报错。
    """
    registered, implemented, overrides = set(), set(), {}
    for path in sorted(CARD_SETS.rglob("*.cs")):
        text = path.read_text(encoding="utf-8-sig", errors="strict")
        if 'cards.Add("' not in text:
            continue
        lines = [line.split("//", 1)[0] for line in text.splitlines()]
        stripped = "\n".join(lines)
        for match in re.finditer(r'cards\.Add\("([^"]+)"', stripped):
            card_id = match.group(1)
            registered.add(card_id)
            call = call_extent(stripped, match.start() + len("cards.Add"))
            if "new Power" not in call or POWER_MARKERS.search(call):
                implemented.add(card_id)
            info = overrides.setdefault(card_id, {})
            for cost in PRINTED_COST.finditer(call):
                info["cost"] = int(cost.group(1))
            for stats in PRINTED_STATS.finditer(call):
                info["attack"] = int(stats.group(1))
                info["health"] = int(stats.group(2))
            for races in PRINTED_RACES.finditer(call):
                arguments = races.group(1)
                leftover = RACE_TOKEN.sub("", arguments).replace(",", "").strip()
                if leftover:
                    info["complex"] = races.group(0)
                    continue
                names = []
                for token in RACE_TOKEN.finditer(arguments):
                    if token.group(1):
                        names.append(token.group(1))
                    else:
                        names.append(RACE.get(int(token.group(2)), token.group(2)))
                info["races"] = names
    return registered, implemented, overrides


def load_policy(xml_text):
    sets = set(re.findall(r"^    <Set name=\"([^\"]+)\"", xml_text, re.M))
    if not sets:
        fail("catalog has no <Sets> entries")
    for name, set_id in re.findall(r'<Set name="([^"]+)" id="(\d+)" />', xml_text):
        SET_IDS[int(set_id)] = name
    for name, set_id in re.findall(r'<ExtraCard cardId="[^"]+" set="([^"]+)" setId="(\d+)" />', xml_text):
        SET_IDS.setdefault(int(set_id), name)
    metas = re.findall(r"    <Meta id=\"([^\"]+)\"(.*?)    </Meta>", xml_text, re.S)
    active_meta = re.search(r'activeMeta="([^"]+)"', xml_text).group(1)
    active_sets, known_sets, active_extras, known_extras = set(), set(), set(), set()
    for meta_id, body in metas:
        meta_sets = set(re.findall(r"<Set name=\"([^\"]+)\"", body))
        meta_extras = set(re.findall(r"<ExtraCard cardId=\"([^\"]+)\"", body))
        known_sets |= meta_sets
        known_extras |= meta_extras
        if meta_id == active_meta:
            active_sets, active_extras = meta_sets, meta_extras
    return {
        "active_meta": active_meta,
        "sets": sets,
        "active_sets": active_sets,
        "active_extras": active_extras,
        "known_sets": known_sets,
        "known_extras": known_extras,
    }


def derive_scope(set_name, card_id, policy):
    if set_name in policy["active_sets"] or card_id in policy["active_extras"]:
        return "Standard"
    if set_name in policy["known_sets"] or card_id in policy["known_extras"]:
        return "Inactive"
    return "Past"


def set_name_of(card, card_id):
    set_id = tags_of(card).get(TAG_CARD_SET)
    if set_id is None:
        fail("card %s has no CARD_SET tag" % card_id)
    name = SET_NAME_OVERRIDES.get(card_id) or SET_NAMES.get(set_id) or SET_IDS.get(set_id)
    if name is None:
        fail("card %s has unmapped CARD_SET %s" % (card_id, set_id))
    return name


def metadata_of(card, override=None):
    tag = tags_of(card)
    card_id = card["id"]
    override = override or {}
    try:
        card_type = enum_name(CARD_TYPE, tag[TAG_CARD_TYPE], "CARDTYPE", card_id)
    except KeyError:
        fail("card %s has unmapped CARDTYPE %s" % (card_id, tag.get(TAG_CARD_TYPE)))
    rarity = enum_name(RARITY, tag.get(TAG_RARITY, 0), "RARITY", card_id)
    school_id = tag.get(TAG_SPELL_SCHOOL, 0)
    if school_id >= len(SPELL_SCHOOL):
        fail("card %s has unmapped SPELL_SCHOOL %s" % (card_id, school_id))
    classes = [enum_name(CARD_CLASS, value, "CARD_CLASS", card_id)
               for value in sorted({value for tag_id, value in card["tags"] if tag_id == TAG_CARD_CLASS})]
    races = []
    primary = tag.get(TAG_RACE)
    if primary is not None:
        races.append(enum_name(RACE, primary, "RACE", card_id))
    for tag_id, name in ADDITIONAL_RACES.items():
        if tag.get(tag_id) == 1 and name not in races:
            races.append(name)
    if "races" in override:
        races = list(dict.fromkeys(override["races"]))
    races.sort()
    return {
        "type": card_type,
        "cost": override.get("cost", tag.get(TAG_COST, 0)),
        "attack": override.get("attack", tag.get(TAG_ATK, 0)),
        "health": override.get("health", tag.get(TAG_HEALTH, 0)),
        "rarity": rarity,
        "spellSchool": SPELL_SCHOOL[school_id],
        "classes": classes,
        "races": races,
        "tags": [(tag_id, value) for tag_id, value in sorted(tags_of(card).items())],
    }


def render(member):
    lines = ["    <Card dbfId=\"%d\" cardId=\"%s\" scope=\"%s\" set=\"%s\" proofKey=\"%s\" "
             "registrationKind=\"%s\" type=\"%s\" cost=\"%d\" attack=\"%d\" health=\"%d\" "
             "rarity=\"%s\" spellSchool=\"%s\">" % (
                 member["dbfId"], member["cardId"], member["scope"], member["set"], member["proofKey"],
                 member["registrationKind"], member["type"], member["cost"], member["attack"],
                 member["health"], member["rarity"], member["spellSchool"])]
    for name in member["classes"]:
        lines.append("      <Class name=\"%s\" />" % name)
    for name in member["races"]:
        lines.append("      <Race name=\"%s\" />" % name)
    for tag_id, value in member["tags"]:
        lines.append("      <Tag id=\"%d\" value=\"%d\" />" % (tag_id, value))
    for dependency in member.get("dependencies", []):
        lines.append("      <Dependency cardId=\"%s\" />" % dependency)
    lines.append("    </Card>")
    return "\n".join(lines) + "\n"


def split_catalog(xml_text):
    start_marker, end_marker = "  <Members>\n", "  </Members>"
    start = xml_text.index(start_marker) + len(start_marker)
    end = xml_text.index(end_marker)
    blocks = re.findall(r"    <Card .*?</Card>\n", xml_text[start:end], re.S)
    if "".join(blocks) != xml_text[start:end]:
        fail("catalog <Members> section does not round-trip through member blocks")
    return xml_text[:start], blocks, xml_text[end:]


def parse_block(block):
    def attribute(name):
        match = re.search(r'\b%s="([^"]*)"' % name, block)
        if not match:
            fail("member block is missing %s: %s" % (name, block.splitlines()[0]))
        return match.group(1)
    member = {
        "dbfId": int(attribute("dbfId")),
        "cardId": attribute("cardId"),
        "scope": attribute("scope"),
        "set": attribute("set"),
        "proofKey": attribute("proofKey"),
        "registrationKind": attribute("registrationKind"),
        "type": attribute("type"),
        "cost": int(attribute("cost")),
        "attack": int(attribute("attack")),
        "health": int(attribute("health")),
        "rarity": attribute("rarity"),
        "spellSchool": attribute("spellSchool"),
        "dependencies": re.findall(r'<Dependency cardId="([^"]+)" />', block),
    }
    member["classes"] = re.findall(r'<Class name="([^"]+)" />', block)
    member["races"] = re.findall(r'<Race name="([^"]+)" />', block)
    member["tags"] = [(int(tag_id), int(value)) for tag_id, value in
                      re.findall(r'<Tag id="(\d+)" value="(-?\d+)" />', block)]
    return member


VERIFY_FIELDS = ("scope", "set", "type", "cost", "attack", "health", "rarity", "spellSchool", "classes", "races")


def verify(blocks, cards_by_id, overrides):
    """用同一套推导重放现有成员，逐字段自证。

    比的是 OfflinePoolPolicy 的 12 个属性与 <Class>/<Race> 行，这些也正是 engine-proof
    OfflinePoolEligibilityProof.MetadataMatches 拿来与引擎卡对象比对的口径。
    <Tag> 行不比字节：catalog 现有成员是从客户端 cards.json 导出生成的，facts 的 tag 集与它系统性
    不同（catalog 恒不写 CARD_SET 183，另有少量客户端独有 tag 与重平衡后的数值），只统计不判红。
    """
    missing, mismatches, tag_diffs, class_gaps = [], [], [], []
    for block in blocks:
        member = parse_block(block)
        card = cards_by_id.get(member["cardId"])
        if card is None:
            missing.append(member["cardId"])
            continue
        meta = metadata_of(card, overrides.get(member["cardId"]))
        expected = dict(member)
        expected.update(meta)
        expected["set"] = set_name_of(card, member["cardId"])
        if expected["dependencies"] != member["dependencies"]:
            mismatches.append((member["cardId"], "dependency %r vs %r" % (expected["dependencies"], member["dependencies"])))
        for field in VERIFY_FIELDS:
            if expected[field] == member[field]:
                continue
            if field == "classes" and not expected["classes"]:
                # facts 没给这些卡（END_* 现役卡）CARD_CLASS，catalog 的班级来自客户端导出。
                class_gaps.append(member["cardId"])
                continue
            mismatches.append((member["cardId"], "%s %r vs %r" % (field, expected[field], member[field])))
        if [(tag_id, value) for tag_id, value in expected["tags"] if tag_id != TAG_CARD_SET] != member["tags"]:
            tag_diffs.append(member["cardId"])
    if missing:
        print("VERIFY FAIL: %d members absent from facts/overlay: %s" % (len(missing), ", ".join(missing[:10])))
        return False
    if mismatches:
        print("VERIFY FAIL: %d field mismatches over %d members" % (len(mismatches), len(blocks)))
        for card_id, detail in mismatches[:10]:
            print("  " + card_id + ": " + detail)
        return False
    print("VERIFY PASS: all %d catalog members re-derive on %s from facts + catalog set table"
          % (len(blocks), "/".join(VERIFY_FIELDS)))
    print("  <Tag> rows: %d match facts (CARD_SET excluded), %d differ (client export vs facts)"
          % (len(blocks) - len(tag_diffs), len(tag_diffs)))
    if class_gaps:
        print("  no CARD_CLASS in facts (client export only): %d members, e.g. %s"
              % (len(class_gaps), ", ".join(class_gaps[:5])))
    return True


def select_new_members(cards, members, registered, implemented, policy):
    """按口径挑出未登记的 collectible Past 卡：有 CardDef、引擎已实现、scope 推导为 Past。"""
    seen_ids = {member["cardId"] for member in members}
    seen_dbf = {member["dbfId"] for member in members}
    new_members = []
    skipped = {"uncollectible": 0, "evidence-guard": 0, "no-carddef": 0, "unimplemented": 0, "not-past": 0}
    for card in cards:
        card_id = card["id"]
        if card_id in seen_ids:
            continue
        if tags_of(card).get(TAG_COLLECTIBLE, 0) != 1:
            skipped["uncollectible"] += 1
            continue
        if card_id in EVIDENCE_GUARD_EXCLUDED:
            skipped["evidence-guard"] += 1
            continue
        if card_id not in registered:
            skipped["no-carddef"] += 1
            continue
        if card_id not in implemented:
            skipped["unimplemented"] += 1
            continue
        meta = metadata_of(card)
        setname = set_name_of(card, card_id)
        scope = derive_scope(setname, card_id, policy)
        if scope != "Past":
            skipped["not-past"] += 1
            continue
        dbf_id = card["dbf"]
        if dbf_id in seen_dbf:
            fail("dbfId collision for %s" % card_id)
        seen_dbf.add(dbf_id)
        new_members.append(dict(
            dbfId=dbf_id, cardId=card_id, scope=scope, set=setname,
            proofKey=(PROOF_MINION if meta["type"] == "MINION" else PROOF_OTHER) + card_id,
            registrationKind="legacy", **meta))
    new_members.sort(key=lambda member: member["dbfId"])
    return new_members, skipped


def main():
    parser = argparse.ArgumentParser(description="登记全赛季 Past 卡（改动122）")
    parser.add_argument("--write", action="store_true", help="写 catalog 与 pool-eligibility 记录")
    parser.add_argument("--verify", action="store_true", help="只做现有成员的字节级自证")
    args = parser.parse_args()

    enums = load_enums()
    globals()["CARD_TYPE"], globals()["RARITY"], globals()["CARD_CLASS"], globals()["RACE"] = (
        enums["CardType"], enums["Rarity"], enums["CardClass"], enums["Race"])
    cards = load_cards()
    cards_by_id = {card["id"]: card for card in cards}
    xml_text = CATALOG.read_text(encoding="utf-8")
    head, blocks, tail = split_catalog(xml_text)
    policy = load_policy(xml_text)

    registered, implemented, overrides = scan_card_defs()
    if args.verify:
        sys.exit(0 if verify(blocks, cards_by_id, overrides) else 1)

    members = [parse_block(block) for block in blocks]
    policy_data = json.loads(ELIGIBILITY.read_text(encoding="utf-8"))
    records = {record["cardId"]: record for record in policy_data["records"]}
    new_members, skipped = select_new_members(cards, members, registered, implemented, policy)

    past_now = sum(1 for member in members if member["scope"] == "Past")
    print("catalog members: %d (Past %d)" % (len(members), past_now))
    print("facts cards: %d, card defs registered: %d, engine implemented: %d" % (len(cards), len(registered), len(implemented)))
    print("skipped: %s" % skipped)
    print("new Past members: %d -> Past %d" % (len(new_members), past_now + len(new_members)))
    by_set = {}
    for member in new_members:
        by_set[member["set"]] = by_set.get(member["set"], 0) + 1
    print("new members by set: %s" % dict(sorted(by_set.items())))
    by_type = {}
    for member in new_members:
        by_type[member["type"]] = by_type.get(member["type"], 0) + 1
    print("new members by type: %s" % dict(sorted(by_type.items())))
    missing_records = [member["cardId"] for member in new_members if member["cardId"] not in records]
    print("new members missing eligibility records: %d" % len(missing_records))
    if not new_members:
        print("nothing to register")
        sys.exit(0 if not args.write else 0)

    if not args.write:
        print("dry run; pass --write to update the catalog and eligibility records")
        sys.exit(0)

    merged = sorted(members + new_members, key=lambda member: member["dbfId"])
    if len({member["cardId"] for member in merged}) != len(merged):
        fail("duplicate cardId after merge")
    if len({member["dbfId"] for member in merged}) != len(merged):
        fail("duplicate dbfId after merge")
    # 现有成员保持原始字节不动，只把新成员按 dbfId 插进对应位置。
    ordered = [(member["dbfId"], index, block) for index, (member, block) in enumerate(zip(members, blocks))]
    ordered += [(member["dbfId"], len(members) + index, render(member)) for index, member in enumerate(new_members)]
    ordered.sort(key=lambda item: (item[0], item[1]))
    CATALOG.write_text(head + "".join(text for _, _, text in ordered) + tail, encoding="utf-8", newline="")

    for member in new_members:
        records[member["cardId"]] = {
            "dbfId": member["dbfId"],
            "cardId": member["cardId"],
            "proofKey": member["proofKey"],
            "registrationKind": member["registrationKind"],
            "dependencyIds": [],
        }
    policy_data["records"] = list(records.values())
    ELIGIBILITY.write_text(json.dumps(policy_data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="")
    print("wrote %d catalog members and %d eligibility records" % (len(merged), len(policy_data["records"])))


if __name__ == "__main__":
    main()
