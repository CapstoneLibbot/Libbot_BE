FROM eclipse-mosquitto:2

RUN apk add --no-cache openssl

COPY docker-entrypoint.sh /usr/local/bin/libot-mqtt-entrypoint.sh
RUN chmod +x /usr/local/bin/libot-mqtt-entrypoint.sh

ENTRYPOINT ["/usr/local/bin/libot-mqtt-entrypoint.sh"]
