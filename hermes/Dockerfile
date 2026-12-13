FROM mcr.microsoft.com/dotnet/sdk:10.0 AS trigger-build
WORKDIR /src
COPY trigger/JJai.EmailTrigger.csproj trigger/
RUN dotnet restore trigger/JJai.EmailTrigger.csproj -r linux-x64
COPY trigger/ trigger/
RUN dotnet publish trigger/JJai.EmailTrigger.csproj -c Release -r linux-x64 \
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o /out

FROM nousresearch/hermes-agent@sha256:0baca7f8fc79c3cac0b06d3537e8d2e98b5ee1283f2d7d73a763d42cabfa579b

USER root
ENV PATH="/command:${PATH}" \
    SSL_CERT_FILE=/etc/ssl/certs/ca-certificates.crt \
    REQUESTS_CA_BUNDLE=/etc/ssl/certs/ca-certificates.crt
COPY config.yaml /opt/hermes/cli-config.yaml.example
COPY SOUL.md /opt/hermes/docker/SOUL.md
COPY SKILL.md /opt/hermes/skills/travel/trip-planner/SKILL.md
COPY skills/electricity-billing/SKILL.md /opt/hermes/skills/productivity/electricity-billing/SKILL.md
COPY skills/electricity-billing/SKILL.md /opt/jjai/skills/electricity-billing/SKILL.md
COPY --from=trigger-build /out/jjai-email-trigger /opt/jjai/jjai-email-trigger
COPY start.sh /opt/jjai/start.sh
RUN sed -i 's/\r$//' /opt/jjai/start.sh /opt/jjai/skills/electricity-billing/SKILL.md && \
    printf '#!/bin/sh\nexport DOTNET_BUNDLE_EXTRACT_BASE_DIR="${HERMES_HOME:-/opt/data}/.dotnet-extract"\nexec /opt/jjai/jjai-email-trigger onedrive "$@"\n' > /usr/local/bin/jjai-onedrive && \
    chmod 755 /opt/jjai/start.sh /opt/jjai/jjai-email-trigger /usr/local/bin/jjai-onedrive && \
    chmod -R a+rX /opt/jjai/skills
EXPOSE 9120 9121
ENTRYPOINT ["/opt/jjai/start.sh"]
