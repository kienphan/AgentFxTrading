# Full tham số cBot live — export 2026-12-08

Nguồn: container đang chạy trên VPS (`docker inspect` Config.Cmd + bảng `Running cBot with parameters` cuối cùng trong log). Tổng 14 bot trên account live.

| # | Container | Algo | Symbol/Period | BotId | Account | Start | Params | DB id |
|---:|---|---|---|---|---|---|---:|---:|
| 1 | [`cbot-live-usdjpy-orb`](cbot-live-usdjpy-orb-params.md) | OrbBot.algo | `USDJPY` `m15` | `orb_usdjpy` | `6094347` | 2026-12-05 03:18:18Z | 48 | 43 |
| 2 | [`cbot-live-gbpjpy-orb`](cbot-live-gbpjpy-orb-params.md) | OrbBot.algo | `GBPJPY` `m15` | `orb_gbpjpy` | `6094347` | 2026-12-05 03:17:48Z | 48 | 41 |
| 3 | [`cbot-live-eurjpy-orb`](cbot-live-eurjpy-orb-params.md) | OrbBot.algo | `EURJPY` `m15` | `orb_eurjpy` | `6094347` | 2026-12-05 03:17:36Z | 48 | 42 |
| 4 | [`cbot-live-us500-orb-re2`](cbot-live-us500-orb-re2-params.md) | OrbRE2Bot.algo | `US500` `m15` | `us500_re2` | `6094347` | 2026-12-05 03:17:23Z | 49 | 60 |
| 5 | [`cbot-live-uk100-orb-re2`](cbot-live-uk100-orb-re2-params.md) | OrbRE2Bot.algo | `UK100` `m15` | `uk100_re2` | `6094347` | 2026-12-05 03:17:10Z | 49 | 59 |
| 6 | [`cbot-live-gbpaud-orb-re2`](cbot-live-gbpaud-orb-re2-params.md) | OrbRE2Bot.algo | `GBPAUD` `m15` | `orb_gbpaud_re2` | `6094347` | 2026-12-05 03:16:57Z | 49 | 51 |
| 7 | [`cbot-live-audjpy-orb-re2`](cbot-live-audjpy-orb-re2-params.md) | OrbRE2Bot.algo | `AUDJPY` `m15` | `orb_audjpy_re2` | `6094347` | 2026-12-05 03:16:44Z | 49 | 50 |
| 8 | [`cbot-live-xauusd-orb-re2`](cbot-live-xauusd-orb-re2-params.md) | OrbRE2Bot.algo | `XAUUSD` `m15` | `orb_xauusd_re2` | `6094347` | 2026-12-05 03:16:31Z | 49 | 47 |
| 9 | [`cbot-ustec-orb-re2`](cbot-ustec-orb-re2-params.md) | OrbRE2Bot.algo | `USTEC` `m15` | `ustec_re2` | `6094347` | 2026-12-05 03:16:18Z | 49 | 6 |
| 10 | [`cbot-us30-orb-re2`](cbot-us30-orb-re2-params.md) | OrbRE2Bot.algo | `US30` `m15` | `us30_re2` | `6094347` | 2026-12-05 03:16:05Z | 49 | 5 |
| 11 | [`cbot-de40-orb-re2`](cbot-de40-orb-re2-params.md) | OrbRE2Bot.algo | `DE40` `m15` | `de40_re2` | `6094347` | 2026-12-05 03:15:52Z | 49 | 11 |
| 12 | [`cbot-live-xauusd-flowrsi-h1`](cbot-live-xauusd-flowrsi-h1-params.md) | FlowRsiBot.algo | `XAUUSD` `h1` | `FlowRSI-XAUUSD-H1` | `6094347` | 2026-12-03 10:49:42Z | 78 | 38 |
| 13 | [`cbot-live-eurjpy-orderflow`](cbot-live-eurjpy-orderflow-params.md) | OrderFlowBot.algo | `EURJPY` `h1` | `cbot-live-eurjpy-orderflow` | `6094347` | 2026-11-26 06:20:04Z | 75 | 49 |
| 14 | [`cbot-live-xauusd-orderflow`](cbot-live-xauusd-orderflow-params.md) | OrderFlowBot.algo | `XAUUSD` `h1` | `cbot-live-xauusd-orderflow` | `6094347` | 2026-11-04 02:19:49Z | 75 | 48 |

Không có lệch giữa DB `run_command` và container đang chạy.

## So với export cũ `docs/exports/flowrsi-h1-*` (2026-12-02)

`cbot-live-xauusd-flowrsi-h1` được chỉnh tham số và restart lúc 2026-12-03 10:49Z. Ba tham số đã đổi so với bản export cũ:

| Tham số | Bản cũ (12-02) | Hiện tại |
|---|---|---|
| `MaxRiskPerTradeMoney` | `50.0` | `100.0` |
| `FixedLots` | `0.01` | `0.02` |
| `MaxAllowedLots` | `0.01` | `0.02` |

Các tham số còn lại của FlowRSI H1 không đổi.
