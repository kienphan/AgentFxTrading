#!/usr/bin/env bash
# cbot-live-us500-orb-re2 - exact live run command (exported from running container 2026-12-05 03:17:23Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | US500 m15 | BotId us500_re2
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-us500-orb-re2
set -euo pipefail

docker run -d \
  --name cbot-live-us500-orb-re2 \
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
  --symbol=US500 \
  --BotId=us500_re2 \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --OpeningRangeMinutes=15 \
  --TickBufferPips=0.5 \
  --MaType=Ema \
  --MaFastLength=10 \
  --MaSlowLength=20 \
  --TrendFilterMode=PriceVsMa \
  --WhipsawGuardEnabled=true \
  --WhipsawWindowMinutes=0 \
  --MaxEntryWindowMinutes=180 \
  --EntryDelayMinutes=30 \
  --SessionOpenHourWinterUtc=14 \
  --SessionOpenMinute=30 \
  --SessionDstRule=US \
  --EodFlattenHourWinterUtc=20 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=60 \
  --MinSlPips=80 \
  --DailyAtrMultiplier=0.8 \
  --TakeProfitRMultiple=1.5 \
  --MaxSpreadPips=50 \
  --FixedLots=0.3 \
  --MaxDollarRiskPerTrade=150 \
  --EnableTrading=true
