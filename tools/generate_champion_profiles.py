#!/usr/bin/env python3
"""Deterministic, offline generator for data/champion_profiles.json and riftbrief/config/champion_profiles.json.

Reads only local files under raw/ and riftbrief/config/meta_rules.json.
Produces identical UTF-8 (LF) JSON in both output locations and runs strict
schema and domain plausibility self-checks.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path
from typing import Any

SCHEMA_VERSION = "1.0.0"

VALID_ROLES = ("TOP", "JUNGLE", "MID", "BOT", "SUPPORT")
VALID_RANGE_TYPES = ("MELEE", "RANGED", "HYBRID")
VALID_JUNGLE_ARCHETYPES = (
    "NONE",
    "FARM_TEMPO",
    "EARLY_SKIRMISHER",
    "TANK_ENGAGE",
    "ASSASSIN_PICK",
    "CONTROL_SPECIALIST",
)
VALID_CLEAR_PATTERNS = ("NONE", "FULL_CLEAR", "THREE_CAMP_GANK", "FLEX_CLEAR")
VALID_LMH = ("LOW", "MEDIUM", "HIGH")
VALID_CC = ("NONE", "SOFT_CC", "HARD_CC")
VALID_EARLY_MID = ("WEAK", "NEUTRAL", "STRONG")
VALID_LATE = ("FALLS_OFF", "NEUTRAL", "HYPER_SCALE")

MERAKI_ROLE_MAP = {
    "TOP": "TOP",
    "JUNGLE": "JUNGLE",
    "MIDDLE": "MID",
    "MID": "MID",
    "BOTTOM": "BOT",
    "BOT": "BOT",
    "UTILITY": "SUPPORT",
    "SUPPORT": "SUPPORT",
}

HYBRID_RANGE_KEYS = {"Jayce", "Nidalee", "Elise", "Gnar", "Kayle"}

# Known zero-hard-CC champions (no hard CC in Q/W/E, and not in heavy_hard_cc_champions).
# Used to guard against false positives in tooltip text (e.g. "slows", "knocks back self", etc.).
KNOWN_NO_HARD_CC_QWE = {
    "Akali",
    "Corki",
    "DrMundo",
    "Ezreal",
    "Fiora",
    "Garen",
    "Gwen",
    "Kaisa",
    "Karthus",
    "Kassadin",
    "Katarina",
    "Kayle",
    "Khazix",
    "Kindred",
    "KogMaw",
    "Lucian",
    "MasterYi",
    "MissFortune",
    "Nasus",
    "Nidalee",
    "Olaf",
    "Rumble",
    "Samira",
    "Sivir",
    "Smolder",
    "Sona",
    "Teemo",
    "Tryndamere",
    "Twitch",
    "Vladimir",
    "Yuumi",
    "Zed",
    "Zeri",
}

# Known immobile champions (must be escape_mobility == "LOW").
KNOWN_LOW_MOBILITY = {
    "Anivia",
    "Annie",
    "Aphelios",
    "Ashe",
    "Brand",
    "Braum",
    "Cassiopeia",
    "Chogath",
    "Darius",
    "DrMundo",
    "Heimerdinger",
    "Hwei",
    "Illaoi",
    "Jhin",
    "Jinx",
    "Karthus",
    "KogMaw",
    "Lux",
    "Malzahar",
    "Milio",
    "MissFortune",
    "Mordekaiser",
    "Morgana",
    "Nasus",
    "Orianna",
    "Senna",
    "Sett",
    "Sion",
    "Sona",
    "Soraka",
    "Swain",
    "Syndra",
    "Taric",
    "TwistedFate",
    "Varus",
    "Veigar",
    "Velkoz",
    "Viktor",
    "Vladimir",
    "Xerath",
    "Yorick",
    "Zyra",
}

KNOWN_HIGH_MOBILITY = {
    "Ahri",
    "Akali",
    "Akshan",
    "Ambessa",
    "Aurora",
    "Belveth",
    "Camille",
    "Ekko",
    "Ezreal",
    "Fiora",
    "Fizz",
    "Gwen",
    "Irelia",
    "Kalista",
    "Kassadin",
    "Katarina",
    "Kayn",
    "Khazix",
    "Kindred",
    "KSante",
    "Leblanc",
    "LeeSin",
    "Lucian",
    "Nidalee",
    "Pyke",
    "Qiyana",
    "Rakan",
    "Riven",
    "Shaco",
    "Talon",
    "Tristana",
    "Tryndamere",
    "Vayne",
    "Yasuo",
    "Yone",
    "Zed",
    "Zeri",
}

HYPER_SCALE_KEYS = {
    "Aphelios",
    "AurelionSol",
    "Azir",
    "Belveth",
    "Cassiopeia",
    "Chogath",
    "Fiora",
    "Gangplank",
    "Gwen",
    "Jax",
    "Jinx",
    "Karthus",
    "Kassadin",
    "Kayle",
    "Kindred",
    "KogMaw",
    "MasterYi",
    "Nasus",
    "Nilah",
    "Ornn",
    "Ryze",
    "Senna",
    "Seraphine",
    "Sion",
    "Smolder",
    "Sona",
    "Twitch",
    "Vayne",
    "Veigar",
    "Viktor",
    "Vladimir",
    "Yuumi",
    "Zeri",
}

WEAK_EARLY_KEYS = {
    "Amumu",
    "AurelionSol",
    "Azir",
    "Belveth",
    "Chogath",
    "Evelynn",
    "Fiddlesticks",
    "Gwen",
    "Jinx",
    "Karthus",
    "Kassadin",
    "Kayle",
    "Kayn",
    "KogMaw",
    "Lillia",
    "Malphite",
    "Malzahar",
    "MasterYi",
    "Nasus",
    "Nilah",
    "Ornn",
    "Ryze",
    "Shyvana",
    "Sion",
    "Smolder",
    "Sona",
    "Twitch",
    "Vayne",
    "Veigar",
    "Vladimir",
    "Yuumi",
    "Zac",
    "Zeri",
}

STRONG_EARLY_KEYS = {
    "Aatrox",
    "Akshan",
    "Ashe",
    "Blitzcrank",
    "Briar",
    "Caitlyn",
    "Cassiopeia",
    "Darius",
    "Draven",
    "Elise",
    "Graves",
    "Heimerdinger",
    "JarvanIV",
    "Jayce",
    "Kalista",
    "Karma",
    "Kled",
    "Leblanc",
    "LeeSin",
    "Leona",
    "Lucian",
    "Lux",
    "MissFortune",
    "Nami",
    "Nautilus",
    "Neeko",
    "Nidalee",
    "Olaf",
    "Orianna",
    "Pantheon",
    "Pyke",
    "Quinn",
    "RekSai",
    "Renekton",
    "Rumble",
    "Sett",
    "Shaco",
    "Syndra",
    "Taliyah",
    "Talon",
    "Teemo",
    "Tristana",
    "Trundle",
    "Urgot",
    "Varus",
    "Vi",
    "Volibear",
    "Warwick",
    "XinZhao",
    "Zoe",
    "Zyra",
}

FALLS_OFF_KEYS = {
    "Blitzcrank",
    "Darius",
    "Draven",
    "Elise",
    "Heimerdinger",
    "JarvanIV",
    "Jayce",
    "Kalista",
    "Karma",
    "Kled",
    "Leblanc",
    "LeeSin",
    "Lucian",
    "Nidalee",
    "Olaf",
    "Pantheon",
    "Pyke",
    "Quinn",
    "RekSai",
    "Renekton",
    "Shaco",
    "Talon",
    "Trundle",
    "Volibear",
    "Warwick",
    "XinZhao",
}

THREE_CAMP_GANK_JUNGLERS = {
    "Elise",
    "JarvanIV",
    "LeeSin",
    "Nunu",
    "Pantheon",
    "RekSai",
    "Shaco",
    "XinZhao",
}

FARM_TEMPO_JUNGLERS = {
    "Belveth",
    "Brand",
    "Diana",
    "Graves",
    "Gwen",
    "Hecarim",
    "Karthus",
    "Kayn",
    "Lillia",
    "MasterYi",
    "Nocturne",
    "Shyvana",
    "Udyr",
    "Viego",
    "Zyra",
}

CONTROL_SPECIALIST_JUNGLERS = {
    "Fiddlesticks",
    "Ivern",
    "Morgana",
    "Taliyah",
}

HIGH_VOLATILITY_KEYS = {
    "Aatrox",
    "Akali",
    "Akshan",
    "Alistar",
    "Ambessa",
    "Belveth",
    "Blitzcrank",
    "Briar",
    "Camille",
    "Darius",
    "Draven",
    "Elise",
    "Fiora",
    "Fizz",
    "Irelia",
    "JarvanIV",
    "Jax",
    "Kalista",
    "Katarina",
    "Khazix",
    "Kled",
    "Leblanc",
    "LeeSin",
    "Leona",
    "Lucian",
    "MasterYi",
    "Nautilus",
    "Nidalee",
    "Nilah",
    "Olaf",
    "Pantheon",
    "Pyke",
    "Qiyana",
    "Rakan",
    "RekSai",
    "Rell",
    "Renekton",
    "Rengar",
    "Riven",
    "Samira",
    "Sett",
    "Shaco",
    "Sylas",
    "Talon",
    "Thresh",
    "Tristana",
    "Tryndamere",
    "Viego",
    "Volibear",
    "Warwick",
    "XinZhao",
    "Yasuo",
    "Yone",
    "Zed",
}

LOW_VOLATILITY_KEYS = {
    "Anivia",
    "AurelionSol",
    "Braum",
    "DrMundo",
    "Ezreal",
    "Ivern",
    "Janna",
    "Kassadin",
    "Kayle",
    "Lulu",
    "Malphite",
    "Malzahar",
    "Maokai",
    "Milio",
    "Morgana",
    "Orianna",
    "Ornn",
    "Seraphine",
    "Shen",
    "Sion",
    "Sivir",
    "Smolder",
    "Sona",
    "Soraka",
    "Veigar",
    "Viktor",
    "Vladimir",
    "Yuumi",
}

# Patterns that strip negation/immunity and self-interrupt clauses before CC detection.
NEGATION_RE = re.compile(
    r"\b(?:immune to|cannot be|cleanses?|removes?|ignores?|while|against|resisting)\s+[a-z\s-]{0,28}",
    re.IGNORECASE,
)

SELF_INTERRUPT_RE = re.compile(
    r"\bif\s+[^.;]{0,110}\b(?:end(?:s|ing)?\s+prematurely|ends?\s+early|is\s+cancel(?:ed|led)|is\s+interrupted)\b",
    re.IGNORECASE,
)

HARD_CC_RE = re.compile(
    r"\b(?:"
    r"stuns?|stunned|stunning|"
    r"roots?|rooted|rooting|snares?|snared|snaring|"
    r"(?:knocks?|knocking)\s+(?:them\s+|enemies\s+|targets?\s+|all\s+enemies\s+)?(?:up|back|aside|away|into)|"
    r"knockup|knock-up|airborne|"
    r"(?:pulls?|pulling)\s+(?:them|enemies|targets?|the\s+target|all)|"
    r"taunts?|taunted|taunting|"
    r"fears?|feared|fearing|flees?|fleeing|"
    r"charms?|charmed|charming|"
    r"suppresses?|suppressed|suppressing|"
    r"polymorphs?|polymorphed|polymorphing|"
    r"drowsy|asleep|(?:puts?|putting)\s+\w+\s+to\s+sleep|"
    r"suspends?|suspended|suspending|"
    r"grounds|grounded|grounding|"
    r"berserks?|berserking"
    r")\b",
    re.IGNORECASE,
)

SOFT_CC_RE = re.compile(
    r"\b(?:slows?|slowed|slowing|blinds?|blinded|blinding|silences?|silenced|silencing|nearsights?|nearsighted|nearsighting|cripples?|crippled|crippling)\b",
    re.IGNORECASE,
)

DASH_BLINK_STEALTH_RE = re.compile(
    r"\b(?:blinks?|dashes?|leaps?|vaults?|tumbles?|lunges?|teleports?|invisib(?:le|ility)|camouflag(?:e|ed)|untargetable)\b",
    re.IGNORECASE,
)

MOVESPEED_RE = re.compile(
    r"\b(?:bonus\s+movement\s+speed|gains?\s+[\d%.]*\s*movement\s+speed|ghosted)\b",
    re.IGNORECASE,
)

AOE_WAVECLEAR_RE = re.compile(
    r"\b(?:all\s+enemies|enemies\s+in\s+(?:a|the)|in\s+a\s+line|in\s+a\s+cone|in\s+an?\s+area|"
    r"surrounding\s+enemies|nearby\s+enemies|passes?\s+through|explodes?|shockwave|cleaves?|splash)\b",
    re.IGNORECASE,
)

HTML_TAG_RE = re.compile(r"<[^>]+>")


def strip_html(text: str) -> str:
    return HTML_TAG_RE.sub(" ", text or "")


def extract_qwe_descriptions(dd_champ: dict[str, Any], meraki_champ: dict[str, Any] | None) -> list[str]:
    descriptions: list[str] = []
    if meraki_champ and isinstance(meraki_champ.get("abilities"), dict):
        abilities = meraki_champ["abilities"]
        for slot in ("Q", "W", "E"):
            for ability in abilities.get(slot, []) or []:
                for effect in ability.get("effects", []) or []:
                    desc = effect.get("description")
                    if isinstance(desc, str) and desc.strip():
                        descriptions.append(desc)
    else:
        spells = dd_champ.get("spells", [])
        for spell in spells[:3]:
            for field in ("description", "tooltip"):
                val = spell.get(field)
                if isinstance(val, str) and val.strip():
                    descriptions.append(strip_html(val))
    return descriptions


def resolve_primary_roles(
    champ_id: int,
    champ_name: str,
    dd_tags: list[str],
    meraki_rates: dict[str, Any],
    meraki_champ: dict[str, Any] | None,
    lane_role_hints: dict[str, list[str]],
) -> list[str]:
    rate_entry = meraki_rates.get(str(champ_id))
    if isinstance(rate_entry, dict):
        role_rates: list[tuple[str, float]] = []
        total = 0.0
        for raw_role, stats in rate_entry.items():
            mapped = MERAKI_ROLE_MAP.get(raw_role.upper())
            if not mapped:
                continue
            pr = float(stats.get("playRate", 0.0)) if isinstance(stats, dict) else 0.0
            if pr > 0.0:
                role_rates.append((mapped, pr))
                total += pr
        if total > 0.0:
            selected = [
                role
                for role, pr in sorted(role_rates, key=lambda x: (-x[1], x[0]))
                if (pr / total) >= 0.12 or pr >= 0.5
            ]
            if not selected and role_rates:
                selected = [sorted(role_rates, key=lambda x: (-x[1], x[0]))[0][0]]
            if selected:
                return selected

    if meraki_champ and isinstance(meraki_champ.get("positions"), list):
        mapped_positions = [
            MERAKI_ROLE_MAP[p.upper()]
            for p in meraki_champ["positions"]
            if isinstance(p, str) and p.upper() in MERAKI_ROLE_MAP
        ]
        deduped = list(dict.fromkeys(mapped_positions))
        if deduped:
            return deduped

    hint_roles = [
        role
        for role in VALID_ROLES
        if any(c.lower() == champ_name.lower() for c in lane_role_hints.get(role, []))
    ]
    if hint_roles:
        return hint_roles

    # Fallback from DataDragon tags
    primary_tag = dd_tags[0] if dd_tags else "Fighter"
    if primary_tag == "Marksman":
        return ["BOT"]
    if primary_tag == "Support":
        return ["SUPPORT"]
    if primary_tag in ("Mage", "Assassin"):
        return ["MID"]
    return ["TOP"]


def resolve_range_type(
    champ_key: str,
    dd_stats: dict[str, Any],
    meraki_champ: dict[str, Any] | None,
) -> str:
    if champ_key in HYBRID_RANGE_KEYS:
        return "HYBRID"
    if meraki_champ:
        attack_type = str(meraki_champ.get("attackType", "")).upper()
        if attack_type in ("MELEE", "RANGED"):
            return attack_type
    attack_range = float(dd_stats.get("attackrange", 175.0))
    return "RANGED" if attack_range >= 350.0 else "MELEE"


def resolve_gank_setup_cc(
    champ_key: str,
    champ_name: str,
    qwe_descriptions: list[str],
    heavy_hard_cc_set: set[str],
) -> str:
    if champ_name.lower() in heavy_hard_cc_set:
        return "HARD_CC"

    self_subject_re = re.compile(
        rf"\b{re.escape(champ_name)}\s+(?:is|will\s+be|can\s+be|becomes?|gets?)\s+[^.;]{{0,110}}",
        re.IGNORECASE,
    )
    cleaned_parts = []
    for d in qwe_descriptions:
        text = SELF_INTERRUPT_RE.sub(" ", d)
        text = self_subject_re.sub(" ", text)
        text = NEGATION_RE.sub(" ", text)
        cleaned_parts.append(text)
    cleaned_text = " ".join(cleaned_parts)

    if champ_key not in KNOWN_NO_HARD_CC_QWE and HARD_CC_RE.search(cleaned_text):
        return "HARD_CC"

    if SOFT_CC_RE.search(cleaned_text):
        return "SOFT_CC"

    return "NONE"


def resolve_escape_mobility(
    champ_key: str,
    qwe_descriptions: list[str],
    meraki_champ: dict[str, Any] | None,
) -> str:
    if champ_key in KNOWN_LOW_MOBILITY:
        return "LOW"
    if champ_key in KNOWN_HIGH_MOBILITY:
        return "HIGH"

    mobility_rating = 0
    if meraki_champ and isinstance(meraki_champ.get("attributeRatings"), dict):
        mobility_rating = int(meraki_champ["attributeRatings"].get("mobility", 0) or 0)

    combined = " ".join(qwe_descriptions)
    has_dash_or_blink = bool(DASH_BLINK_STEALTH_RE.search(combined))
    has_ms = bool(MOVESPEED_RE.search(combined))

    if mobility_rating >= 3 or (mobility_rating >= 2 and has_dash_or_blink):
        return "HIGH"
    if has_dash_or_blink or mobility_rating == 2 or has_ms:
        return "MEDIUM"
    return "LOW"


def resolve_power_curve(
    champ_key: str,
    primary_roles: list[str],
    meraki_roles: set[str],
    dd_tags: list[str],
    dd_stats: dict[str, Any],
) -> dict[str, str]:
    # Early
    if champ_key in WEAK_EARLY_KEYS:
        early = "WEAK"
    elif champ_key in STRONG_EARLY_KEYS:
        early = "STRONG"
    else:
        base_ad = float(dd_stats.get("attackdamage", 58.0))
        base_hp = float(dd_stats.get("hp", 590.0))
        if "JUGGERNAUT" in meraki_roles and base_ad >= 62.0 and base_hp >= 610.0:
            early = "STRONG"
        elif "ENCHANTER" in meraki_roles and primary_roles[0] == "SUPPORT":
            early = "NEUTRAL"
        elif "MARKSMAN" in meraki_roles and base_ad < 57.0:
            early = "WEAK"
        else:
            early = "NEUTRAL"

    # Late
    if champ_key in HYPER_SCALE_KEYS:
        late = "HYPER_SCALE"
    elif champ_key in FALLS_OFF_KEYS:
        late = "FALLS_OFF"
    else:
        hp_per_lvl = float(dd_stats.get("hpperlevel", 98.0))
        ad_per_lvl = float(dd_stats.get("attackdamageperlevel", 3.0))
        if "MARKSMAN" in meraki_roles and ad_per_lvl >= 3.2 and early != "STRONG":
            late = "HYPER_SCALE"
        elif "ASSASSIN" in meraki_roles and hp_per_lvl < 102.0 and early == "STRONG":
            late = "FALLS_OFF"
        else:
            late = "NEUTRAL"

    # Mid
    if early == "WEAK" and late == "HYPER_SCALE":
        mid = "NEUTRAL"
    elif early == "STRONG" and late == "FALLS_OFF":
        mid = "STRONG"
    elif "DIVER" in meraki_roles or "BURST" in meraki_roles or "ASSASSIN" in meraki_roles or "VANGUARD" in meraki_roles:
        mid = "STRONG"
    elif "Mage" in dd_tags or "Fighter" in dd_tags:
        mid = "STRONG" if early != "WEAK" else "NEUTRAL"
    else:
        mid = "NEUTRAL"

    return {"early": early, "mid": mid, "late": late}


def resolve_waveclear_early(
    champ_key: str,
    primary_roles: list[str],
    meraki_roles: set[str],
    qwe_descriptions: list[str],
    power_curve: dict[str, str],
) -> str:
    low_clear_keys = {
        "Alistar",
        "Blitzcrank",
        "Braum",
        "Camille",
        "Ezreal",
        "Fiora",
        "Kassadin",
        "Kayle",
        "Leona",
        "Nasus",
        "Nautilus",
        "Pyke",
        "Rakan",
        "Shen",
        "Sona",
        "Soraka",
        "Taric",
        "Thresh",
        "Trundle",
        "Vayne",
        "Warwick",
        "Yuumi",
    }
    high_clear_keys = {
        "Anivia",
        "AurelionSol",
        "Azir",
        "Brand",
        "Caitlyn",
        "Corki",
        "Darius",
        "Garen",
        "Graves",
        "Heimerdinger",
        "Hwei",
        "Illaoi",
        "Jinx",
        "Karma",
        "Karthus",
        "Lux",
        "Malzahar",
        "Morgana",
        "Neeko",
        "Orianna",
        "Rumble",
        "Ryze",
        "Seraphine",
        "Sivir",
        "Syndra",
        "Taliyah",
        "Tristana",
        "Velkoz",
        "Viktor",
        "Xerath",
        "Yasuo",
        "Yone",
        "Ziggs",
        "Zyra",
    }
    if champ_key in low_clear_keys:
        return "LOW"
    if champ_key in high_clear_keys:
        return "HIGH"

    aoe_hits = sum(1 for d in qwe_descriptions if AOE_WAVECLEAR_RE.search(d))
    if "ARTILLERY" in meraki_roles or ("BATTLEMAGE" in meraki_roles and power_curve["early"] != "WEAK"):
        return "HIGH"
    if primary_roles[0] == "SUPPORT" and not ({"MAGE", "ARTILLERY", "BURST"} & meraki_roles):
        return "LOW"
    if aoe_hits >= 3 and power_curve["early"] != "WEAK":
        return "HIGH"
    if aoe_hits >= 1:
        return "MEDIUM"
    return "LOW"


def resolve_lane_prio_early(
    range_type: str,
    waveclear_early: str,
    power_curve: dict[str, str],
) -> str:
    if power_curve["early"] == "WEAK":
        return "LOW"
    if power_curve["early"] == "STRONG":
        if range_type in ("RANGED", "HYBRID") or waveclear_early == "HIGH":
            return "HIGH"
        return "HIGH" if waveclear_early == "MEDIUM" else "MEDIUM"
    # Neutral early
    if range_type == "RANGED" and waveclear_early == "HIGH" and power_curve["late"] != "HYPER_SCALE":
        return "HIGH"
    if range_type == "MELEE" and waveclear_early == "LOW":
        return "LOW"
    return "MEDIUM"


def resolve_volatility(
    champ_key: str,
    meraki_roles: set[str],
    gank_setup_cc: str,
    power_curve: dict[str, str],
) -> str:
    if champ_key in HIGH_VOLATILITY_KEYS:
        return "HIGH"
    if champ_key in LOW_VOLATILITY_KEYS:
        return "LOW"
    if {"ASSASSIN", "DIVER", "SKIRMISHER"} & meraki_roles:
        return "HIGH"
    if {"ENCHANTER", "WARDEN"} & meraki_roles:
        return "LOW"
    if power_curve["early"] == "STRONG" and gank_setup_cc == "HARD_CC":
        return "HIGH"
    return "MEDIUM"


def resolve_jungle_archetype_and_clear(
    champ_key: str,
    primary_roles: list[str],
    meraki_roles: set[str],
    dd_tags: list[str],
    power_curve: dict[str, str],
) -> tuple[str, str]:
    if "JUNGLE" not in primary_roles:
        return ("NONE", "NONE")

    if champ_key in CONTROL_SPECIALIST_JUNGLERS:
        archetype = "CONTROL_SPECIALIST"
    elif champ_key in FARM_TEMPO_JUNGLERS:
        archetype = "FARM_TEMPO"
    elif "VANGUARD" in meraki_roles or "WARDEN" in meraki_roles or (dd_tags and dd_tags[0] == "Tank"):
        archetype = "TANK_ENGAGE"
    elif "ASSASSIN" in meraki_roles:
        archetype = "ASSASSIN_PICK"
    elif "SPECIALIST" in meraki_roles or "CATCHER" in meraki_roles or "ENCHANTER" in meraki_roles:
        archetype = "CONTROL_SPECIALIST"
    elif power_curve["early"] == "STRONG" or ({"DIVER", "SKIRMISHER", "JUGGERNAUT"} & meraki_roles):
        archetype = "EARLY_SKIRMISHER"
    else:
        archetype = "FARM_TEMPO"

    if champ_key in THREE_CAMP_GANK_JUNGLERS:
        clear_pattern = "THREE_CAMP_GANK"
    elif archetype == "FARM_TEMPO":
        clear_pattern = "FULL_CLEAR"
    elif archetype == "CONTROL_SPECIALIST":
        clear_pattern = "FULL_CLEAR"
    elif archetype == "TANK_ENGAGE":
        clear_pattern = "FLEX_CLEAR" if champ_key in ("Poppy", "Nunu") else "FULL_CLEAR"
    elif archetype == "ASSASSIN_PICK":
        clear_pattern = "FULL_CLEAR" if champ_key in ("Evelynn", "Nocturne") else "FLEX_CLEAR"
    else:
        clear_pattern = "FLEX_CLEAR"

    return (archetype, clear_pattern)


def validate_profiles(payload: dict[str, Any], expected_dd_keys: set[str]) -> None:
    assert payload.get("schema_version") == SCHEMA_VERSION, "Invalid schema_version"
    assert isinstance(payload.get("source_patch"), str) and payload["source_patch"], "Missing source_patch"
    assert isinstance(payload.get("updated_at"), str) and payload["updated_at"].endswith("Z"), "Invalid updated_at"

    champions = payload.get("champions")
    assert isinstance(champions, dict), "champions must be a dict"
    actual_keys = set(champions.keys())
    missing = expected_dd_keys - actual_keys
    extra = actual_keys - expected_dd_keys
    assert not missing, f"Missing champions from DataDragon: {sorted(missing)}"
    assert not extra, f"Unexpected extra champions: {sorted(extra)}"
    assert len(champions) >= 160, f"Expected >= 160 champions, got {len(champions)}"

    for key, prof in champions.items():
        assert isinstance(prof["champion_id"], int) and prof["champion_id"] > 0, f"{key}: invalid champion_id"
        assert prof["key"] == key, f"{key}: key mismatch"
        assert isinstance(prof["name"], str) and prof["name"].strip(), f"{key}: invalid name"

        roles = prof["primary_roles"]
        assert isinstance(roles, list) and len(roles) >= 1, f"{key}: primary_roles empty"
        assert all(r in VALID_ROLES for r in roles), f"{key}: invalid roles {roles}"

        assert prof["range_type"] in VALID_RANGE_TYPES, f"{key}: invalid range_type"
        assert prof["jungle_archetype"] in VALID_JUNGLE_ARCHETYPES, f"{key}: invalid jungle_archetype"
        assert prof["clear_pattern"] in VALID_CLEAR_PATTERNS, f"{key}: invalid clear_pattern"
        assert (prof["jungle_archetype"] == "NONE") == (prof["clear_pattern"] == "NONE"), (
            f"{key}: jungle_archetype/clear_pattern NONE mismatch"
        )
        assert prof["lane_prio_early"] in VALID_LMH, f"{key}: invalid lane_prio_early"
        assert prof["waveclear_early"] in VALID_LMH, f"{key}: invalid waveclear_early"
        assert prof["volatility"] in VALID_LMH, f"{key}: invalid volatility"
        assert prof["gank_setup_cc"] in VALID_CC, f"{key}: invalid gank_setup_cc"
        assert prof["escape_mobility"] in VALID_LMH, f"{key}: invalid escape_mobility"

        pc = prof["power_curve"]
        assert isinstance(pc, dict), f"{key}: power_curve not dict"
        assert pc["early"] in VALID_EARLY_MID, f"{key}: invalid power_curve.early"
        assert pc["mid"] in VALID_EARLY_MID, f"{key}: invalid power_curve.mid"
        assert pc["late"] in VALID_LATE, f"{key}: invalid power_curve.late"
        assert isinstance(prof["tags"], list) and all(isinstance(t, str) for t in prof["tags"]), f"{key}: invalid tags"

    # Domain plausibility self-checks
    for hs_key in ("Kayle", "Kassadin", "Smolder", "Veigar", "KogMaw"):
        p = champions[hs_key]
        assert p["power_curve"]["late"] == "HYPER_SCALE", f"{hs_key} must be HYPER_SCALE"
        assert p["lane_prio_early"] != "HIGH", f"{hs_key} must NOT have lane_prio_early == HIGH"

    for imm_key in ("Jinx", "Ashe", "KogMaw", "Orianna", "Syndra", "Viktor", "Darius", "Mordekaiser", "Soraka"):
        p = champions[imm_key]
        assert p["escape_mobility"] == "LOW", f"{imm_key} must have escape_mobility == LOW, got {p['escape_mobility']}"

    for no_cc_key in ("Ezreal", "MasterYi", "Kaisa", "Lucian", "Sivir", "Vladimir", "Katarina", "Fiora", "Gwen", "Nidalee", "Akshan", "LeeSin", "Fizz", "Malphite"):
        p = champions[no_cc_key]
        assert p["gank_setup_cc"] != "HARD_CC", f"{no_cc_key} must NOT have gank_setup_cc == HARD_CC, got {p['gank_setup_cc']}"

    for expected_cc_key, expected_cc in (
        ("Warwick", "HARD_CC"),
        ("Jinx", "HARD_CC"),
        ("Draven", "HARD_CC"),
        ("Volibear", "HARD_CC"),
        ("Lillia", "SOFT_CC"),
        ("LeeSin", "SOFT_CC"),
        ("Akshan", "NONE"),
    ):
        actual_cc = champions[expected_cc_key]["gank_setup_cc"]
        assert actual_cc == expected_cc, f"{expected_cc_key} expected gank_setup_cc={expected_cc}, got {actual_cc}"

    # Verify all curated override sets contain only valid DataDragon keys (no typos/dead keys)
    override_sets = {
        "HYBRID_RANGE_KEYS": HYBRID_RANGE_KEYS,
        "KNOWN_LOW_MOBILITY": KNOWN_LOW_MOBILITY,
        "KNOWN_HIGH_MOBILITY": KNOWN_HIGH_MOBILITY,
        "HYPER_SCALE_KEYS": HYPER_SCALE_KEYS,
        "WEAK_EARLY_KEYS": WEAK_EARLY_KEYS,
        "STRONG_EARLY_KEYS": STRONG_EARLY_KEYS,
        "FALLS_OFF_KEYS": FALLS_OFF_KEYS,
        "HIGH_VOLATILITY_KEYS": HIGH_VOLATILITY_KEYS,
        "LOW_VOLATILITY_KEYS": LOW_VOLATILITY_KEYS,
        "KNOWN_NO_HARD_CC_QWE": KNOWN_NO_HARD_CC_QWE,
    }
    for set_name, keys in override_sets.items():
        unknown = keys - expected_dd_keys
        assert not unknown, f"{set_name} contains unknown DataDragon keys: {sorted(unknown)}"

    for hybrid_key in HYBRID_RANGE_KEYS:
        assert champions[hybrid_key]["range_type"] == "HYBRID", f"{hybrid_key} must be HYBRID"


def main() -> int:
    repo_root = Path(__file__).resolve().parent.parent
    raw_dir = repo_root / "raw"
    meta_rules_path = repo_root / "riftbrief" / "config" / "meta_rules.json"

    dd_full = json.loads((raw_dir / "ddragon_championFull.json").read_text(encoding="utf-8"))
    meraki_rates_doc = json.loads((raw_dir / "meraki_championrates.json").read_text(encoding="utf-8"))
    meraki_champs = json.loads((raw_dir / "meraki_champions.json").read_text(encoding="utf-8"))
    meta_rules = json.loads(meta_rules_path.read_text(encoding="utf-8"))

    manifest_path = raw_dir / "manifest.json"
    if manifest_path.exists():
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
        updated_at = str(manifest.get("fetched_at_utc", "2026-01-01T00:00:00Z"))
    else:
        updated_at = "2026-01-01T00:00:00Z"

    source_patch = str(dd_full["version"])
    dd_data: dict[str, dict[str, Any]] = dd_full["data"]
    meraki_rates: dict[str, Any] = meraki_rates_doc.get("data", {})

    high_healing_set = {c.lower() for c in meta_rules.get("high_healing_champions", [])}
    moderate_healing_set = {c.lower() for c in meta_rules.get("moderate_healing_champions", [])}
    heavy_hard_cc_set = {c.lower() for c in meta_rules.get("heavy_hard_cc_champions", [])}
    lane_role_hints: dict[str, list[str]] = meta_rules.get("lane_role_hints", {})

    # Index Meraki champions by both key and numeric id for resilient lookup
    meraki_by_id: dict[int, dict[str, Any]] = {}
    for m_entry in meraki_champs.values():
        if isinstance(m_entry, dict) and isinstance(m_entry.get("id"), int):
            meraki_by_id[m_entry["id"]] = m_entry

    champions_out: dict[str, dict[str, Any]] = {}
    for champ_key in sorted(dd_data.keys()):
        dd_champ = dd_data[champ_key]
        champ_id = int(dd_champ["key"])
        champ_name = str(dd_champ["name"])
        dd_tags = [str(t) for t in dd_champ.get("tags", [])]
        dd_stats = dd_champ.get("stats", {})

        meraki_champ = meraki_champs.get(champ_key) or meraki_by_id.get(champ_id)
        meraki_roles = {
            str(r).upper()
            for r in (meraki_champ.get("roles", []) if meraki_champ else [])
        }
        qwe_descriptions = extract_qwe_descriptions(dd_champ, meraki_champ)

        primary_roles = resolve_primary_roles(
            champ_id, champ_name, dd_tags, meraki_rates, meraki_champ, lane_role_hints
        )
        range_type = resolve_range_type(champ_key, dd_stats, meraki_champ)
        gank_setup_cc = resolve_gank_setup_cc(champ_key, champ_name, qwe_descriptions, heavy_hard_cc_set)
        escape_mobility = resolve_escape_mobility(champ_key, qwe_descriptions, meraki_champ)
        power_curve = resolve_power_curve(champ_key, primary_roles, meraki_roles, dd_tags, dd_stats)
        waveclear_early = resolve_waveclear_early(
            champ_key, primary_roles, meraki_roles, qwe_descriptions, power_curve
        )
        lane_prio_early = resolve_lane_prio_early(range_type, waveclear_early, power_curve)
        volatility = resolve_volatility(champ_key, meraki_roles, gank_setup_cc, power_curve)
        jungle_archetype, clear_pattern = resolve_jungle_archetype_and_clear(
            champ_key, primary_roles, meraki_roles, dd_tags, power_curve
        )

        tags = list(dd_tags)
        name_lower = champ_name.lower()
        if name_lower in high_healing_set and "HighHealing" not in tags:
            tags.append("HighHealing")
        elif name_lower in moderate_healing_set and "ModerateHealing" not in tags:
            tags.append("ModerateHealing")
        if name_lower in heavy_hard_cc_set and "HeavyHardCc" not in tags:
            tags.append("HeavyHardCc")

        champions_out[champ_key] = {
            "champion_id": champ_id,
            "key": champ_key,
            "name": champ_name,
            "primary_roles": primary_roles,
            "range_type": range_type,
            "jungle_archetype": jungle_archetype,
            "clear_pattern": clear_pattern,
            "lane_prio_early": lane_prio_early,
            "waveclear_early": waveclear_early,
            "volatility": volatility,
            "gank_setup_cc": gank_setup_cc,
            "escape_mobility": escape_mobility,
            "power_curve": power_curve,
            "tags": tags,
        }

    payload = {
        "schema_version": SCHEMA_VERSION,
        "source_patch": source_patch,
        "updated_at": updated_at,
        "champions": champions_out,
    }

    validate_profiles(payload, set(dd_data.keys()))

    serialized = json.dumps(payload, indent=2, ensure_ascii=False) + "\n"

    out_data = repo_root / "data" / "champion_profiles.json"
    out_config = repo_root / "riftbrief" / "config" / "champion_profiles.json"
    out_data.parent.mkdir(parents=True, exist_ok=True)
    out_config.parent.mkdir(parents=True, exist_ok=True)

    out_data.write_text(serialized, encoding="utf-8", newline="\n")
    out_config.write_text(serialized, encoding="utf-8", newline="\n")

    print(
        f"Generated {len(champions_out)} champion profiles for patch {source_patch} "
        f"(schema {SCHEMA_VERSION}) -> data/champion_profiles.json & riftbrief/config/champion_profiles.json"
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
