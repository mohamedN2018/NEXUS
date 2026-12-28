FROM python:3.12-alpine
RUN apk add --no-cache wireguard-tools-wg nftables iproute2-minimal iproute2-tc
COPY nexus_gateway.py /usr/local/bin/nexus-gateway
RUN chmod 0755 /usr/local/bin/nexus-gateway && mkdir -m 0700 /data
VOLUME /data
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 CMD ["nexus-gateway", "health"]
# The agent handles SIGTERM itself, so no shell or init is needed in front of it.
ENTRYPOINT ["nexus-gateway"]
CMD ["serve"]
