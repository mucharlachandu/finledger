# Build context is the repository root:  docker build -f src/FinLedger.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props FinLedger.slnx ./
COPY src/FinLedger.Domain/FinLedger.Domain.csproj src/FinLedger.Domain/
COPY src/FinLedger.Application/FinLedger.Application.csproj src/FinLedger.Application/
COPY src/FinLedger.Infrastructure/FinLedger.Infrastructure.csproj src/FinLedger.Infrastructure/
COPY src/FinLedger.Api/FinLedger.Api.csproj src/FinLedger.Api/
RUN dotnet restore src/FinLedger.Api/FinLedger.Api.csproj
COPY src/ src/
RUN dotnet publish src/FinLedger.Api/FinLedger.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN mkdir /data && chown app:app /data
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__FinLedger="Data Source=/data/finledger.db"
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "FinLedger.Api.dll"]
