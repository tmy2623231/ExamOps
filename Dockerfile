# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ExamOps.sln ExamOps.csproj ./
RUN dotnet restore ExamOps.sln

COPY . .
RUN dotnet publish ExamOps.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl tzdata \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish ./
COPY docker/entrypoint.sh /app/entrypoint.sh

RUN sed -i 's/\r$//' /app/entrypoint.sh \
    && chmod +x /app/entrypoint.sh \
    && mkdir -p /app/Data/logs /app/Data/uploads /app/Data/export /app/Data/tmp /app/Data/keys /app/Data/backup /app/config \
    && chown -R app:app /app/Data /app/config

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS="" \
    EXAMOPS_PORT=5080 \
    TZ=Asia/Shanghai \
    DOTNET_EnableDiagnostics=0

USER app

EXPOSE 5080
VOLUME ["/app/Data"]

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD sh -c 'curl -fsS "http://127.0.0.1:${EXAMOPS_PORT:-5080}/health/ready" || exit 1'

ENTRYPOINT ["/app/entrypoint.sh"]
