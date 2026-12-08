#!/usr/bin/env bash
# cbot-live-eurjpy-orderflow - exact live run command (exported from running container 2026-11-26 06:20:04Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | EURJPY h1 | BotId cbot-live-eurjpy-orderflow
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-eurjpy-orderflow
set -euo pipefail

docker run -d \
  --name cbot-live-eurjpy-orderflow \
  --restart unless-stopped \
  --network host \
  -v /root:/root \
  -v /root/AgentFxTrading:/workspace \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrderFlowBot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --full-access \
  --symbol=EURJPY \
  --period=h1 \
  --PeriodMinutes=60 \
  --BotId=cbot-live-eurjpy-orderflow \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --RiskSizingEnabled=false \
  --FixedLots=0.01 \
  --MaxSpreadPips=3.0 \
  --TradeStartHourUtc=0 \
  --TradeEndHourUtc=11 \
  --SlBufferAtr=0.5 \
  --MinSlPips=10
