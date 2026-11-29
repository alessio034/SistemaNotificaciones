#!/bin/bash
# Mensajes en la cola de envíos y en su DLQ:  docker exec sn-localstack bash /scripts/ver-colas.sh
for COLA in notificaciones-envios notificaciones-envios-dlq; do
  URL=$(awslocal sqs get-queue-url --queue-name $COLA --query QueueUrl --output text)
  awslocal sqs get-queue-attributes --queue-url "$URL" \
    --attribute-names ApproximateNumberOfMessages ApproximateNumberOfMessagesNotVisible RedrivePolicy \
    --query "Attributes" --output json | sed "s/^{/{ \"cola\": \"$COLA\",/"
done
