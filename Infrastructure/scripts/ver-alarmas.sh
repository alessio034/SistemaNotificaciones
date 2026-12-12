#!/bin/bash
# Estado de las alarmas del Sistema de Notificaciones:  docker exec sn-localstack bash /scripts/ver-alarmas.sh
awslocal cloudwatch describe-alarms --region us-east-1 \
  --query "MetricAlarms[].{Alarma:AlarmName,Estado:StateValue,Metrica:MetricName,Umbral:Threshold,Motivo:StateReason}" \
  --output table
