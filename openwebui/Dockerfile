FROM ghcr.io/astral-sh/uv:0.13.12 AS uv

FROM nousresearch/hermes-agent@sha256:a86ace4d4177485ce136c1160ad65a641211268e733e7ea6078fe6761bacb06e
USER root
COPY --from=uv /uv /usr/local/bin/uv
# Hermes ships Python 3.14; Open WebUI needs 3.11–3.12, so it gets its own uv-managed venv.
ENV UV_PYTHON_INSTALL_DIR=/opt/uv-python UV_NO_CACHE=1 UV_LINK_MODE=copy
# The base image pins uv exclude-newer for Hermes; the PyTorch index has no
# upload dates, so run this install without inherited uv config/env.
WORKDIR /tmp
RUN env -u UV_EXCLUDE_NEWER uv venv --no-config --python 3.11 /opt/openwebui \
 && env -u UV_EXCLUDE_NEWER uv pip install --no-config --python /opt/openwebui/bin/python --index-url https://download.pytorch.org/whl/cpu torch \
 && env -u UV_EXCLUDE_NEWER uv pip install --no-config --python /opt/openwebui/bin/python open-webui==0.13.5 \
 && chown -R hermes:hermes /opt/openwebui \
 && rm /usr/local/bin/uv

# Non-secret Open WebUI settings. Task generators are disabled because every
# auxiliary call would otherwise start a full Hermes agent run.
ENV ENABLE_OLLAMA_API=false \
    ENABLE_OPENAI_API=true \
    WEBUI_AUTH=true \
    ENABLE_SIGNUP=false \
    DEFAULT_USER_ROLE=pending \
    DEFAULT_MODELS=hermes-agent \
    WEBUI_NAME="Hermes výlety" \
    ENABLE_TITLE_GENERATION=false \
    ENABLE_TAGS_GENERATION=false \
    ENABLE_FOLLOW_UP_GENERATION=false \
    ENABLE_AUTOCOMPLETE_GENERATION=false \
    ENABLE_SEARCH_QUERY_GENERATION=false \
    ENABLE_RETRIEVAL_QUERY_GENERATION=false \
    ENABLE_WEB_SEARCH=false \
    ENABLE_CODE_EXECUTION=false \
    ENABLE_CODE_INTERPRETER=false \
    ENABLE_COMMUNITY_SHARING=false \
    ENABLE_VERSION_UPDATE_CHECK=false \
    ENABLE_WEBSOCKET_SUPPORT=false \
    AIOHTTP_CLIENT_TIMEOUT=1800 \
    ANONYMIZED_TELEMETRY=false \
    DO_NOT_TRACK=true \
    SCARF_NO_ANALYTICS=true

WORKDIR /app
COPY start.sh /app/start.sh
COPY hermes /app/hermes
COPY skills /app/skills
RUN sed -i 's/\r$//' /app/start.sh && chmod 755 /app/start.sh \
 && chown hermes:hermes /opt/data && chmod 700 /opt/data
USER hermes
EXPOSE 8080
ENTRYPOINT ["/app/start.sh"]
