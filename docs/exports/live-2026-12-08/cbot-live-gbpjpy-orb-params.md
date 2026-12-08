# cbot-live-gbpjpy-orb — tham số chạy bot

| Mục | Giá trị |
|---|---|
| Container | `cbot-live-gbpjpy-orb` |
| Account | `6094347` (live) |
| Symbol / Period | `GBPJPY` / `m15` |
| BotId | `orb_gbpjpy` |
| Algo | `OrbBot.algo` |
| Image | `ghcr.io/spotware/ctrader-console:latest` |
| Container start | `2026-12-05 03:17:48Z` |
| Nguồn | `docker inspect` (Config.Cmd) + bảng `Running cBot with parameters` cuối cùng trong container log |
| DB cbot_configs | id=41 |

Command chạy đầy đủ: [`cbot-live-gbpjpy-orb-run.sh`](cbot-live-gbpjpy-orb-run.sh).

## Tham số hiệu lực

| # | Tham số | Giá trị | Nguồn | Mặc định | Nhóm |
|---:|---|---|---|---|---|
| 1 | `Symbol` | `GBPJPY` | cmd arg | `` | Runtime |
| 2 | `Period` | `m15` | cmd arg | `` | Runtime |
| 3 | `BotId` | `orb_gbpjpy` | cmd arg | `"ORB"` | General |
| 4 | `AccountLabel` | `live` | cmd arg | `"demo"` | General |
| 5 | `ShowLogs` | `True` | default value | `true` | General |
| 6 | `EnableTrading` | `True` | default value | `true` | General |
| 7 | `SessionOpenHourWinterUtc` | `0` | cmd arg | `13` | Session |
| 8 | `SessionOpenMinute` | `0` | cmd arg | `0` | Session |
| 9 | `SessionDstRule` | `Europe` | cmd arg | `OrbDstRule.US` | Session |
| 10 | `OpeningRangeMinutes` | `15` | cmd arg | `15` | Session |
| 11 | `EodFlattenHourWinterUtc` | `16` | cmd arg | `21` | Session |
| 12 | `EodFlattenMinute` | `55` | cmd arg | `0` | Session |
| 13 | `Direction` | `0` | default value | `OrbDirection.Both` | Session |
| 14 | `MaxTradesPerSession` | `1` | default value | `1` | Session |
| 15 | `AllowReentryAfterSl` | `False` | default value | `false` | Session |
| 16 | `MaxEntryWindowMinutes` | `180` | default value | `180` | Session |
| 17 | `MinOrWidthPips` | `10.0` | cmd arg | `20.0` | Opening Range |
| 18 | `BufferPips` | `2.0` | cmd arg | `3.0` | Opening Range |
| 19 | `PrevDayOrSlEnabled` | `False` | default value | `false` | Prev-Day OR |
| 20 | `DailyAtrMultiplier` | `0.5` | cmd arg | `1.0` | Risk |
| 21 | `DailyAtrPeriod` | `14` | default value | `14` | Risk |
| 22 | `TakeProfitRMultiple` | `1.5` | cmd arg | `0.0` | Risk |
| 23 | `BreakevenTriggerR` | `1.0` | cmd arg | `0.0` | Risk |
| 24 | `BreakevenOffsetPips` | `3.0` | cmd arg | `5.0` | Risk |
| 25 | `PartialCloseRatio` | `` | default value | `0.0` | Risk |
| 26 | `TrailTriggerR` | `` | default value | `0.0` | Risk |
| 27 | `TrailDistanceR` | `1` | default value | `1.0` | Risk |
| 28 | `MaxBreakoutDistancePips` | `` | default value | `0.0` | Breakout Quality |
| 29 | `InvalidateWhenTooFar` | `False` | default value | `false` | Breakout Quality |
| 30 | `AtrBreakoutFilterEnabled` | `False` | default value | `false` | Breakout Quality |
| 31 | `AtrPeriod` | `14` | default value | `14` | Breakout Quality |
| 32 | `AtrMinMultiple` | `0.35` | default value | `0.35` | Breakout Quality |
| 33 | `AtrMinPipsFloor` | `` | default value | `0.0` | Breakout Quality |
| 34 | `AtrRequireFullBars` | `False` | default value | `false` | Breakout Quality |
| 35 | `AtrExcludeOrWindowBars` | `True` | default value | `true` | Breakout Quality |
| 36 | `StopMode` | `DailyAtr` | cmd arg | `OrbStopMode.DailyAtr` | Risk |
| 37 | `FixedSlPips` | `` | default value | `0.0` | Risk |
| 38 | `MinSlPips` | `15.0` | cmd arg | `300.0` | Risk |
| 39 | `TakeProfitPips` | `` | default value | `0.0` | Risk |
| 40 | `DefaultSlPips` | `50` | default value | `50.0` | Risk |
| 41 | `RiskPerTradePercent` | `0.2` | default value | `0.2` | Risk |
| 42 | `FixedLots` | `0.2` | cmd arg | `0.1` | Risk |
| 43 | `MaxAllowedLots` | `5` | default value | `5.0` | Risk |
| 44 | `MaxDollarRiskPerTrade` | `100` | default value | `100.0` | Risk |
| 45 | `MaxSpreadPips` | `5.0` | cmd arg | `50.0` | Risk |
| 46 | `ApiUrl` | `http://127.0.0.1:8000/trade` | cmd arg | `"http://127.0.0.1:8000/trade"` | Reporting |
| 47 | `AiReportUrl` | `http://127.0.0.1:8000/portfolio/report` | cmd arg | `"http://127.0.0.1:8000/portfolio/report"` | Reporting |
| 48 | `ReconcileClosedHours` | `24` | default value | `24` | Reporting |

Tổng: 48 tham số.
