ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e
ARG DOTNET_ASPNET_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0.16-noble@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4

FROM ${DOTNET_SDK_IMAGE} AS build
WORKDIR /src

COPY BlazorShop.Presentation/BlazorShop.API/BlazorShop.API.csproj BlazorShop.Presentation/BlazorShop.API/
COPY BlazorShop.Infrastructure/BlazorShop.Infrastructure.csproj BlazorShop.Infrastructure/
COPY BlazorShop.Application/BlazorShop.Application.csproj BlazorShop.Application/
COPY BlazorShop.Domain/BlazorShop.Domain.csproj BlazorShop.Domain/
COPY BlazorShop.ServiceDefaults/BlazorShop.ServiceDefaults.csproj BlazorShop.ServiceDefaults/

RUN dotnet restore BlazorShop.Presentation/BlazorShop.API/BlazorShop.API.csproj

COPY BlazorShop.Presentation/BlazorShop.API/ BlazorShop.Presentation/BlazorShop.API/
COPY BlazorShop.Infrastructure/ BlazorShop.Infrastructure/
COPY BlazorShop.Application/ BlazorShop.Application/
COPY BlazorShop.Domain/ BlazorShop.Domain/
COPY BlazorShop.ServiceDefaults/ BlazorShop.ServiceDefaults/

RUN dotnet publish BlazorShop.Presentation/BlazorShop.API/BlazorShop.API.csproj \
    --configuration Release \
    --output /app/publish \
    /p:UseAppHost=false

FROM ${DOTNET_ASPNET_IMAGE} AS final
WORKDIR /app

# Service the Noble APT packages for CVE-2026-109518.
RUN apt-get update \
    && apt-get -o Acquire::Retries=0 install -y --only-upgrade --no-install-recommends apt libapt-pkg6.0t64 \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

RUN mkdir -p /app/uploads

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "BlazorShop.API.dll"]
