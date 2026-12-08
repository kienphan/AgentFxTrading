# cbot-live-xauusd-orderflow — tham số chạy bot

| Mục | Giá trị |
|---|---|
| Container | `cbot-live-xauusd-orderflow` |
| Account | `6094347` (live) |
| Symbol / Period | `XAUUSD` / `h1` |
| BotId | `cbot-live-xauusd-orderflow` |
| Algo | `OrderFlowBot.algo` |
| Image | `ghcr.io/spotware/ctrader-console:latest` |
| Container start | `2026-11-04 02:19:49Z` |
| Nguồn | `docker inspect` (Config.Cmd) + bảng `Running cBot with parameters` cuối cùng trong container log |
| DB cbot_configs | id=48 |

Command chạy đầy đủ: [`cbot-live-xauusd-orderflow-run.sh`](cbot-live-xauusd-orderflow-run.sh).

## Tham số hiệu lực

| # | Tham số | Giá trị | Nguồn | Mặc định | Nhóm |
|---:|---|---|---|---|---|
| 1 | `Symbol` | `XAUUSD` | cmd arg | `` | Runtime |
| 2 | `Period` | `h1` | cmd arg | `` | Runtime |
| 3 | `BotId` | `cbot-live-xauusd-orderflow` | cmd arg | `"ORDERFLOW"` | General |
| 4 | `AccountLabel` | `live` | cmd arg | `"OrderFlow"` | General |
| 5 | `DryRun` | `False` | default value | `false` | General |
| 6 | `ShowLogs` | `True` | default value | `true` | General |
| 7 | `PeriodMinutes` | `60` | cmd arg | `30` | Footprint |
| 8 | `WarmupBars` | `96` | default value | `96` | Footprint |
| 9 | `MaxBarsKept` | `300` | default value | `300` | Footprint |
| 10 | `SeedHistory` | `True` | default value | `true` | Footprint |
| 11 | `SeedLoadCalls` | `5` | default value | `5` | Footprint |
| 12 | `SeedZoneBars` | `96` | default value | `96` | Footprint |
| 13 | `SeedMaxTicks` | `3000000` | default value | `3000000` | Footprint |
| 14 | `StateDir` | `/root/ctrader_data/orderflow_state` | default value | `"/root/ctrader_data/orderflow_state"` | Footprint |
| 15 | `MaxStateGapHours` | `48` | default value | `48` | Footprint |
| 16 | `EmaFastPeriod` | `20` | default value | `20` | Footprint |
| 17 | `EmaSlowPeriod` | `50` | default value | `50` | Footprint |
| 18 | `AtrPeriod` | `14` | default value | `14` | Footprint |
| 19 | `RejectionWickFactor` | `2` | default value | `2.0` | Footprint |
| 20 | `UseClusters` | `True` | default value | `true` | Zones |
| 21 | `ClusterFactor` | `2` | default value | `2.0` | Zones |
| 22 | `ClusterMinLevels` | `2` | default value | `2` | Zones |
| 23 | `ClusterMinVolumeShare` | `0.15` | default value | `0.15` | Zones |
| 24 | `RequireTrendForClusters` | `True` | default value | `true` | Zones |
| 25 | `UseMultiNodes` | `True` | default value | `true` | Zones |
| 26 | `MultiNodeToleranceTicks` | `1` | default value | `1` | Zones |
| 27 | `MultiNodeMinBars` | `2` | default value | `2` | Zones |
| 28 | `UseStacked` | `True` | default value | `true` | Zones |
| 29 | `StackRatio` | `3` | default value | `3.0` | Zones |
| 30 | `StackMinLevels` | `3` | default value | `3` | Zones |
| 31 | `UseProfileZones` | `True` | default value | `true` | Zones |
| 32 | `ProfileBars` | `48` | default value | `48` | Zones |
| 33 | `ProfileRefreshBars` | `12` | default value | `12` | Zones |
| 34 | `ProfileWidthTicks` | `2` | default value | `2` | Zones |
| 35 | `ProfileConfirmations` | `1` | default value | `1` | Zones |
| 36 | `MaxZoneTicks` | `40` | default value | `40` | Zones |
| 37 | `ZoneMaxAgeBars` | `400` | default value | `400` | Zones |
| 38 | `MaxActiveZones` | `20` | default value | `20` | Zones |
| 39 | `BreakoutBars` | `2` | default value | `2` | Entry |
| 40 | `TouchToleranceTicks` | `1` | default value | `1` | Entry |
| 41 | `ConfirmationsSetups` | `1` | default value | `1` | Entry |
| 42 | `MaxSpreadPips` | `50` | default value | `50.0` | Entry |
| 43 | `MaxTradesPerDay` | `3` | default value | `3` | Entry |
| 44 | `TradeStartHourUtc` | `0` | cmd arg | `0` | Entry |
| 45 | `TradeEndHourUtc` | `11` | cmd arg | `0` | Entry |
| 46 | `RiskSizingEnabled` | `false` | cmd arg | `true` | Risk |
| 47 | `RiskPerTradePercent` | `0.2` | default value | `0.2` | Risk |
| 48 | `FixedLots` | `0.01` | cmd arg | `0.0` | Risk |
| 49 | `MaxAllowedLots` | `5` | default value | `5.0` | Risk |
| 50 | `MaxDollarRiskPerTrade` | `100` | default value | `100.0` | Risk |
| 51 | `SlMode` | `0` | default value | `OrderFlowSlMode.Area` | Risk |
| 52 | `SlBufferAtr` | `0.25` | default value | `0.25` | Risk |
| 53 | `FixedSlPips` | `20` | default value | `20.0` | Risk |
| 54 | `LowVolumeFraction` | `0.2` | default value | `0.2` | Risk |
| 55 | `MinSlPips` | `1` | default value | `1.0` | Risk |
| 56 | `MinRR` | `1.5` | default value | `1.5` | Risk |
| 57 | `TpNextHvn` | `True` | default value | `true` | Risk |
| 58 | `TpHvnFactor` | `1.5` | default value | `1.5` | Risk |
| 59 | `TpBufferPips` | `1` | default value | `1.0` | Risk |
| 60 | `BreakEvenR` | `` | default value | `0.0` | Management |
| 61 | `TrailStartR` | `2` | default value | `2.0` | Management |
| 62 | `TrailAtrMult` | `2.5` | default value | `2.5` | Management |
| 63 | `UseAtrTrail` | `False` | default value | `false` | Management |
| 64 | `OrderFlowExitBars` | `2` | default value | `2` | Management |
| 65 | `UseOrderFlowExit` | `True` | default value | `true` | Management |
| 66 | `UseDeltaConfirm` | `True` | default value | `true` | Confirmations |
| 67 | `UseAbsorption` | `True` | default value | `true` | Confirmations |
| 68 | `AbsorptionFactor` | `2` | default value | `2.0` | Confirmations |
| 69 | `AbsorptionBars` | `3` | default value | `3` | Confirmations |
| 70 | `ConfirmBars` | `3` | default value | `3` | Confirmations |
| 71 | `UseDivergence` | `True` | default value | `true` | Confirmations |
| 72 | `DivergenceLookback` | `20` | default value | `20` | Confirmations |
| 73 | `ApiUrl` | `http://127.0.0.1:8000/trade` | cmd arg | `"http://127.0.0.1:8000/trade"` | Reporting |
| 74 | `AiReportUrl` | `http://127.0.0.1:8000/portfolio/report` | cmd arg | `"http://127.0.0.1:8000/portfolio/report"` | Reporting |
| 75 | `ReconcileClosedHours` | `24` | default value | `24` | Reporting |

Tổng: 75 tham số.
