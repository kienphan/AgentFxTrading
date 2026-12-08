# cbot-live-xauusd-orb-re2 — tham số chạy bot

| Mục | Giá trị |
|---|---|
| Container | `cbot-live-xauusd-orb-re2` |
| Account | `6094347` (live) |
| Symbol / Period | `XAUUSD` / `m15` |
| BotId | `orb_xauusd_re2` |
| Algo | `OrbRE2Bot.algo` |
| Image | `ghcr.io/spotware/ctrader-console:latest` |
| Container start | `2026-12-05 03:16:31Z` |
| Nguồn | `docker inspect` (Config.Cmd) + bảng `Running cBot with parameters` cuối cùng trong container log |
| DB cbot_configs | id=47 |

Command chạy đầy đủ: [`cbot-live-xauusd-orb-re2-run.sh`](cbot-live-xauusd-orb-re2-run.sh).

## Tham số hiệu lực

| # | Tham số | Giá trị | Nguồn | Mặc định | Nhóm |
|---:|---|---|---|---|---|
| 1 | `Symbol` | `XAUUSD` | cmd arg | `` | Runtime |
| 2 | `Period` | `m15` | cmd arg | `` | Runtime |
| 3 | `BotId` | `orb_xauusd_re2` | cmd arg | `"ORB-RE2"` | General |
| 4 | `AccountLabel` | `live` | cmd arg | `"demo"` | General |
| 5 | `ShowLogs` | `True` | default value | `true` | General |
| 6 | `EnableTrading` | `True` | default value | `true` | General |
| 7 | `AdoptedBotIds` | `` | default value | `""` | General |
| 8 | `SessionOpenHourWinterUtc` | `14` | cmd arg | `13` | Session |
| 9 | `SessionOpenMinute` | `30` | cmd arg | `0` | Session |
| 10 | `SessionDstRule` | `US` | cmd arg | `Re2DstRule.US` | Session |
| 11 | `OpeningRangeMinutes` | `15` | cmd arg | `15` | Session |
| 12 | `EodFlattenHourWinterUtc` | `20` | cmd arg | `21` | Session |
| 13 | `EodFlattenMinute` | `55` | cmd arg | `0` | Session |
| 14 | `Direction` | `0` | default value | `Re2Direction.Both` | Session |
| 15 | `MaxTradesPerSession` | `1` | default value | `1` | Session |
| 16 | `AllowReentryAfterSl` | `False` | default value | `false` | Session |
| 17 | `MaxEntryWindowMinutes` | `180` | cmd arg | `180` | Session |
| 18 | `EntryDelayMinutes` | `30` | cmd arg | `0` | Session |
| 19 | `MinOrWidthPips` | `150.0` | cmd arg | `20.0` | Opening Range |
| 20 | `TickBufferPips` | `0.5` | cmd arg | `0.5` | Opening Range |
| 21 | `TrendFilterMode` | `PriceVsMa` | cmd arg | `Re2TrendMode.PriceVsMa` | Trend Filter |
| 22 | `MaType` | `Ema` | cmd arg | `Re2MaType.Ema` | Trend Filter |
| 23 | `MaFastLength` | `10` | cmd arg | `10` | Trend Filter |
| 24 | `MaSlowLength` | `20` | cmd arg | `20` | Trend Filter |
| 25 | `TrendBufferPips` | `` | default value | `0.0` | Trend Filter |
| 26 | `MaxMaDistanceAtrMult` | `` | default value | `0.0` | Trend Filter |
| 27 | `AtrPeriod` | `14` | default value | `14` | ATR Band |
| 28 | `MinAtrPips` | `` | default value | `0.0` | ATR Band |
| 29 | `MaxAtrPips` | `` | default value | `0.0` | ATR Band |
| 30 | `WhipsawGuardEnabled` | `true` | cmd arg | `true` | Whipsaw |
| 31 | `WhipsawWindowMinutes` | `0` | cmd arg | `0.0` | Whipsaw |
| 32 | `DailyAtrMultiplier` | `1.0` | cmd arg | `0.5` | Risk |
| 33 | `MinSlPips` | `300.0` | cmd arg | `10.0` | Risk |
| 34 | `TakeProfitRMultiple` | `1.0` | cmd arg | `2.0` | Risk |
| 35 | `TakeProfitPips` | `` | default value | `0.0` | Risk |
| 36 | `DefaultSlPips` | `50` | default value | `50.0` | Risk |
| 37 | `BreakevenTriggerR` | `` | default value | `0.0` | Risk |
| 38 | `BreakevenOffsetPips` | `2` | default value | `2.0` | Risk |
| 39 | `PartialCloseRatio` | `` | default value | `0.0` | Risk |
| 40 | `TrailTriggerR` | `` | default value | `0.0` | Risk |
| 41 | `TrailDistanceR` | `1` | default value | `1.0` | Risk |
| 42 | `RiskPerTradePercent` | `0.2` | default value | `0.2` | Risk |
| 43 | `FixedLots` | `0.02` | cmd arg | `0.1` | Risk |
| 44 | `MaxAllowedLots` | `5` | default value | `5.0` | Risk |
| 45 | `MaxDollarRiskPerTrade` | `120.0` | cmd arg | `100.0` | Risk |
| 46 | `MaxSpreadPips` | `80.0` | cmd arg | `50.0` | Risk |
| 47 | `ApiUrl` | `http://127.0.0.1:8000/trade` | cmd arg | `"http://127.0.0.1:8000/trade"` | Reporting |
| 48 | `AiReportUrl` | `http://127.0.0.1:8000/portfolio/report` | cmd arg | `"http://127.0.0.1:8000/portfolio/report"` | Reporting |
| 49 | `ReconcileClosedHours` | `24` | default value | `24` | Reporting |

Tổng: 49 tham số.
