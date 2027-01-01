"""Render the autonomy request in Home Assistant around clock changes, without devices or Windows."""

import asyncio
import json
import tempfile
from datetime import UTC, datetime
from pathlib import Path
from unittest.mock import patch

from homeassistant import bootstrap, config_entries, loader
from homeassistant.core import HomeAssistant
from homeassistant.helpers.template import Template
from homeassistant.util import dt as dt_util

# Test-Tray.ps1 checks that the application sends exactly this text.
QUERY = (Path(__file__).parent / "query.jinja").read_text(encoding="utf-8")
FIXED = "{% set t = '08:00' %}"

# Zone, target, current time, expected target, or the date on which the target time is skipped.
CASES = [
    # Clocks in Kyiv go back from 04:00 to 03:00 on 25 October 2026, so 03:45 comes twice.
    ("Europe/Kyiv", "03:45", "2026-10-24T03:50+03:00", "2026-10-25T03:45+03:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T02:15+03:00", "2026-10-25T03:45+03:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T03:15+03:00", "2026-10-25T03:45+03:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T03:45+03:00", "2026-10-25T03:45+02:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T03:50+03:00", "2026-10-25T03:45+02:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T03:15+02:00", "2026-10-25T03:45+02:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T03:45+02:00", "2026-10-26T03:45+02:00"),
    ("Europe/Kyiv", "03:45", "2026-10-25T12:00+02:00", "2026-10-26T03:45+02:00"),
    ("Europe/Kyiv", "08:00", "2026-10-24T22:00+03:00", "2026-10-25T08:00+02:00"),
    ("Europe/Kyiv", "02:30", "2026-10-25T03:15+02:00", "2026-10-26T02:30+02:00"),
    # They go forward from 03:00 to 04:00 on 29 March 2026, so 03:45 does not exist.
    ("Europe/Kyiv", "03:45", "2026-03-28T03:15+02:00", "2026-03-28T03:45+02:00"),
    ("Europe/Kyiv", "03:45", "2026-03-28T22:00+02:00", "2026-03-29"),
    ("Europe/Kyiv", "03:45", "2026-03-29T02:15+02:00", "2026-03-29"),
    ("Europe/Kyiv", "03:45", "2026-03-29T02:50+02:00", "2026-03-29"),
    ("Europe/Kyiv", "03:45", "2026-03-29T04:10+03:00", "2026-03-30T03:45+03:00"),
    ("Europe/Kyiv", "03:00", "2026-03-29T02:15+02:00", "2026-03-29"),
    ("Europe/Kyiv", "04:00", "2026-03-29T02:15+02:00", "2026-03-29T04:00+03:00"),
    ("Europe/Kyiv", "08:00", "2026-03-28T22:00+02:00", "2026-03-29T08:00+03:00"),
    # The change happens at midnight.
    ("America/Havana", "00:30", "2025-11-01T23:00-04:00", "2025-11-02T00:30-04:00"),
    ("America/Havana", "00:30", "2025-11-02T00:40-04:00", "2025-11-02T00:30-05:00"),
    ("America/Havana", "00:30", "2025-03-08T23:00-05:00", "2025-03-09"),
    ("America/Havana", "00:30", "2025-03-09T01:10-04:00", "2025-03-10T00:30-04:00"),
    # The repeated hour ends at midnight.
    ("America/Santiago", "23:30", "2025-04-05T23:40-03:00", "2025-04-05T23:30-04:00"),
    ("America/Santiago", "23:30", "2025-04-05T23:40-04:00", "2025-04-06T23:30-04:00"),
    ("UTC", "03:45", "2026-10-25T03:15+00:00", "2026-10-25T03:45+00:00"),
    ("UTC", "03:45", "2026-10-25T03:45+00:00", "2026-10-26T03:45+00:00"),
]


async def run(directory):
    hass = HomeAssistant(directory)
    loader.async_setup(hass)
    hass.config.skip_pip = True
    hass.config_entries = config_entries.ConfigEntries(hass, {})
    await loader.async_get_custom_components(hass)
    assert await bootstrap.async_load_base_functionality(hass)
    hass.states.async_set("sensor.a", "6", {"unit_of_measurement": "h", "friendly_name": "Runtime"})
    assert QUERY.count(FIXED) == 1
    helper = QUERY.replace(FIXED, "{% set t = states('input_datetime.target') %}")

    def render(source, now):
        with patch.multiple(
            dt_util,
            utcnow=lambda: now.astimezone(UTC),
            now=lambda zone=None: now.astimezone(zone or dt_util.DEFAULT_TIME_ZONE),
        ):
            return json.loads(Template(source, hass).async_render(parse_result=False))

    failed = 0
    for zone, target, now, expected in CASES:
        await hass.config.async_set_time_zone(zone)
        moment = datetime.fromisoformat(now)
        skipped = expected if len(expected) == 10 else None
        instant = None if skipped else datetime.fromisoformat(expected).timestamp()
        hass.states.async_set("input_datetime.target", target + ":00")
        for source in (QUERY.replace("'08:00'", f"'{target}'"), helper):
            data = render(source, moment)
            good = (data["now"], data["target"], data.get("skipped")) == (moment.timestamp(), instant, skipped)
            away = "no target" if data["target"] is None else f"{(data['target'] - data['now']) / 60:.0f} min away"
            print("PASS" if good else "FAIL", zone, "target", data["raw"], "at", now, "->", away, data.get("skipped") or "")
            failed += not good
    assert not failed, f"{failed} wrong targets"

    for value in ("unknown", "2026-10-25 08:00:00", "24:00"):
        hass.states.async_set("input_datetime.target", value)
        data = render(helper, datetime(2026, 1, 15, tzinfo=UTC))
        assert (data["raw"], data["target"], data["skipped"]) == (value, None, None), data
        assert data["runtime"] == ["6", "h", "Runtime"] and data["loads"] == [], data
    print("PASS unusable helpers and readings")
    await hass.async_stop(force=True)


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run with assertions enabled")
    with tempfile.TemporaryDirectory() as directory:
        asyncio.run(run(directory))
