# Base dotnet image
FROM mcr.microsoft.com/dotnet/aspnet:11.0.1 AS base
WORKDIR /app
EXPOSE 80
EXPOSE 443

# Add curl to template.
# CDP PLATFORM HEALTHCHECK REQUIREMENT
# Remove Pebble (unused service manager in the Ubuntu base image) whose embedded
# Go stdlib is flagged as vulnerable. Not managed by dpkg, so apt can't patch it.
RUN apt update && \
    apt upgrade -y && \
    apt install curl -y && \
    apt install dnsutils -y && \
    apt install iputils-ping -y && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/*  && \
    rm -f /usr/bin/pebble && \
    rm -rf /var/lib/pebble

# Build stage image
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY .config/dotnet-tools.json .config/dotnet-tools.json
COPY .csharpierrc .csharpierrc
COPY .csharpierignore .csharpierignore

RUN dotnet tool restore

COPY src/BtmsGateway/BtmsGateway.csproj src/BtmsGateway/BtmsGateway.csproj
COPY src/BtmsGateway.Contract/BtmsGateway.Contract.csproj src/BtmsGateway.Contract/BtmsGateway.Contract.csproj
COPY tests/BtmsGateway.Test/BtmsGateway.Test.csproj tests/BtmsGateway.Test/BtmsGateway.Test.csproj
COPY tests/Testing/Testing.csproj tests/Testing/Testing.csproj
COPY tests/BtmsGateway.IntegrationTests/BtmsGateway.IntegrationTests.csproj tests/BtmsGateway.IntegrationTests/BtmsGateway.IntegrationTests.csproj
COPY tests/BtmsGateway.Contract.Test/BtmsGateway.Contract.Test.csproj tests/BtmsGateway.Contract.Test/BtmsGateway.Contract.Test.csproj
COPY BtmsGateway.sln BtmsGateway.sln

COPY NuGet.config NuGet.config
ARG DEFRA_NUGET_PAT

RUN dotnet restore

COPY src/BtmsGateway src/BtmsGateway
COPY src/BtmsGateway.Contract src/BtmsGateway.Contract
COPY tests/BtmsGateway.Test tests/BtmsGateway.Test
COPY tests/Testing tests/Testing
COPY tests/BtmsGateway.Contract.Test tests/BtmsGateway.Contract.Test
COPY tests/BtmsGateway.IntegrationTests tests/BtmsGateway.IntegrationTests

RUN dotnet csharpier check .

RUN dotnet build src/BtmsGateway/BtmsGateway.csproj --no-restore -c Release

RUN dotnet test --no-restore --filter "Category!=IntegrationTest"

FROM build AS publish
RUN dotnet publish src/BtmsGateway -c Release -o /app/publish /p:UseAppHost=false

ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true

# Final production image
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
COPY --from=mcr.microsoft.com/dotnet/aspnet:7.0 /etc/ssl/openssl.cnf /etc/ssl/openssl.cnf
EXPOSE 8085
USER app
ENTRYPOINT ["dotnet", "BtmsGateway.dll"]
