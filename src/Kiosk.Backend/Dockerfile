# Build from the repo root:  docker build -f src/Kiosk.Backend/Dockerfile -t cafe-kiosk-backend .
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Kiosk.Backend/Kiosk.Backend.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
# /data holds the SQLite DB and the Data Protection key ring. Mount a volume, and protect the key ring
# with a certificate (DataProtection__CertificatePath) — see README "Encryption at rest".
ENV ConnectionStrings__Kiosk="Data Source=/data/kiosk.db" \
    DataProtection__KeyDirectory=/data/keys \
    ASPNETCORE_URLS=http://+:8080
RUN mkdir -p /data && chown app /data
VOLUME /data
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Kiosk.Backend.dll"]
