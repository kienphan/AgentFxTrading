#!/usr/bin/env bash
# cbot-ustec-orb-re2 - exact live run command (exported from running container 2026-12-05 03:16:18Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | USTEC m15 | BotId ustec_re2
# To recreate, remove the existing container first:
#   docker rm -f cbot-ustec-orb-re2
set -euo pipefail

docker run -d \
  --name cbot-ustec-orb-re2 \
  --restart unless-stopped \
  --network host \
  -v /root:/root \
  -v /root/AgentFxTrading:/workspace \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrbRE2Bot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --period=m15 \
  --full-access \
  --symbol=USTEC \
  --BotId=ustec_re2 \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --OpeningRangeMinutes=15 \
  --TickBufferPips=0.5 \
  --MaType=Ema \
  --MaFastLength=10 \
  --MaSlowLength=20 \
  --WhipsawGuardEnabled=true \
  --WhipsawWindowMinutes=0 \
  --MaxEntryWindowMinutes=180 \
  --TrendFilterMode=PriceVsMa \
  --SessionOpenHourWinterUtc=14 \
  --SessionOpenMinute=30 \
  --SessionDstRule=US \
  --EodFlattenHourWinterUtc=20 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=70.0 \
  --DailyAtrMultiplier=0.8 \
  --MinSlPips=60.0 \
  --TakeProfitRMultiple=2.0 \
  --EntryDelayMinutes=30 \
  --FixedLots=0.2
