#!/usr/bin/env bash
# cbot-de40-orb-re2 - exact live run command (exported from running container 2026-12-05 03:15:52Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | DE40 m15 | BotId de40_re2
# To recreate, remove the existing container first:
#   docker rm -f cbot-de40-orb-re2
set -euo pipefail

docker run -d \
  --name cbot-de40-orb-re2 \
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
  --symbol=DE40 \
  --BotId=de40_re2 \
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
  --MaxMaDistanceAtrMult=1.5 \
  --SessionOpenHourWinterUtc=8 \
  --SessionOpenMinute=0 \
  --SessionDstRule=Europe \
  --EodFlattenHourWinterUtc=15 \
  --EodFlattenMinute=55 \
  --MinOrWidthPips=60.0 \
  --DailyAtrMultiplier=0.8 \
  --MinSlPips=50.0 \
  --TakeProfitRMultiple=1.4 \
  --FixedLots=0.2 \
  --EntryDelayMinutes=0
