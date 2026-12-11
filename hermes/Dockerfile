FROM nousresearch/hermes-agent@sha256:0baca7f8fc79c3cac0b06d3537e8d2e98b5ee1283f2d7d73a763d42cabfa579b

USER root
ENV PATH="/command:${PATH}" \
    SSL_CERT_FILE=/etc/ssl/certs/ca-certificates.crt \
    REQUESTS_CA_BUNDLE=/etc/ssl/certs/ca-certificates.crt
COPY config.yaml /opt/hermes/cli-config.yaml.example
COPY SOUL.md /opt/hermes/docker/SOUL.md
COPY SKILL.md /opt/hermes/skills/travel/trip-planner/SKILL.md
COPY start.sh /opt/jjai/start.sh
COPY plugins/jjai-workspace/plugin.yaml plugins/jjai-workspace/__init__.py /opt/jjai/plugins/jjai-workspace/
RUN sed -i 's/\r$//' /opt/jjai/start.sh /opt/jjai/plugins/jjai-workspace/* && chmod 755 /opt/jjai/start.sh && \
    chmod -R a+rX /opt/jjai/plugins
EXPOSE 9120
ENTRYPOINT ["/opt/jjai/start.sh"]
