#!/bin/bash
# Sistema de Notificaciones · se ejecuta solo cuando LocalStack termina de arrancar.
# Crea la cola de envíos y su DLQ (R3 + R4).
#
#   gateway ──SendMessage──> notificaciones-envios (SQS) ──> EnviosService
#                                      │
#                                      └──(3 recepciones sin borrar)──> notificaciones-envios-dlq
#
# VisibilityTimeout = 5: un mensaje recibido y NO borrado vuelve a aparecer a los 5 s (así se reintenta).
# maxReceiveCount = 3: a la cuarta recepción, SQS lo mueve a la DLQ en vez de entregarlo.
set -euo pipefail
R=us-east-1
CUENTA=000000000000

awslocal sqs create-queue --queue-name notificaciones-envios-dlq --region $R \
  --attributes '{"MessageRetentionPeriod":"1209600"}' > /dev/null

awslocal sqs create-queue --queue-name notificaciones-envios --region $R \
  --attributes '{"VisibilityTimeout":"5","RedrivePolicy":"{\"deadLetterTargetArn\":\"arn:aws:sqs:us-east-1:000000000000:notificaciones-envios-dlq\",\"maxReceiveCount\":\"3\"}"}' > /dev/null

echo "Notificaciones listo: cola notificaciones-envios con DLQ notificaciones-envios-dlq (maxReceiveCount 3)"

# Tarea 3 · observabilidad como código: tema de alarmas, las dos alarmas predictivas (una por SLO) y el dashboard.
awslocal cloudformation deploy --region $R --stack-name notificaciones-observabilidad \
  --template-file /cloudformation/observabilidad.yml > /dev/null
echo "Observabilidad lista: alarmas Predictiva-SLO-Envio y Predictiva-SLO-Latencia; dashboard SistemaNotificaciones"
