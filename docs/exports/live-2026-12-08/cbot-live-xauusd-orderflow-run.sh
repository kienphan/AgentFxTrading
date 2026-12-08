#!/usr/bin/env bash
# cbot-live-xauusd-orderflow - exact live run command (exported from running container 2026-11-04 02:19:49Z)
# Source of truth: docker inspect (Config.Cmd) + the last effective-parameter table in the container log.
# Account 6094347 (live) | XAUUSD h1 | BotId cbot-live-xauusd-orderflow
# To recreate, remove the existing container first:
#   docker rm -f cbot-live-xauusd-orderflow
set -euo pipefail

docker run -d \
  --name cbot-live-xauusd-orderflow \
  --restart unless-stopped \
  --network host \
  -v /root/AgentFxTrading:/workspace \
  -v /root:/root \
  ghcr.io/spotware/ctrader-console:latest \
  run \
  /workspace/cBot/OrderFlowBot.algo \
  --ctid=senior1206@gmail.com \
  --pwd-file=/root/ctrader_data/ctid_pwd \
  --account=6094347 \
  --full-access \
  --symbol=XAUUSD \
  --period=h1 \
  --PeriodMinutes=60 \
  --BotId=cbot-live-xauusd-orderflow \
  --AccountLabel=live \
  --ApiUrl=http://127.0.0.1:8000/trade \
  --AiReportUrl=http://127.0.0.1:8000/portfolio/report \
  --RiskSizingEnabled=false \
  --FixedLots=0.01 \
  --TradeStartHourUtc=0 \
  --TradeEndHourUtc=11
