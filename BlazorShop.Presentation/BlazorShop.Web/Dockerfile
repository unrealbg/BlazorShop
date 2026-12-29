ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e
ARG NGINX_IMAGE=nginx:1.30.9-alpine@sha256:83cc137be6094da4a311e2882a048eb15d463ff06250f4c05dd611d27468bdce

FROM ${DOTNET_SDK_IMAGE} AS build
WORKDIR /src

RUN apt-get update \
    && apt-get -o Acquire::Retries=0 install -y --no-install-recommends nodejs npm \
    && rm -rf /var/lib/apt/lists/*

COPY BlazorShop.Presentation/BlazorShop.Web/BlazorShop.Web.csproj BlazorShop.Presentation/BlazorShop.Web/
COPY BlazorShop.Presentation/BlazorShop.Web.Shared/BlazorShop.Web.Shared.csproj BlazorShop.Presentation/BlazorShop.Web.Shared/
COPY BlazorShop.Domain/BlazorShop.Domain.csproj BlazorShop.Domain/

RUN dotnet restore BlazorShop.Presentation/BlazorShop.Web/BlazorShop.Web.csproj

COPY BlazorShop.Presentation/BlazorShop.Web/package.json BlazorShop.Presentation/BlazorShop.Web/package.json
COPY BlazorShop.Presentation/BlazorShop.Web/package-lock.json BlazorShop.Presentation/BlazorShop.Web/package-lock.json

RUN npm ci --prefix BlazorShop.Presentation/BlazorShop.Web

COPY BlazorShop.Presentation/BlazorShop.Web.Shared/ BlazorShop.Presentation/BlazorShop.Web.Shared/
COPY BlazorShop.Presentation/BlazorShop.Web/ BlazorShop.Presentation/BlazorShop.Web/
COPY BlazorShop.Domain/ BlazorShop.Domain/

RUN dotnet publish BlazorShop.Presentation/BlazorShop.Web/BlazorShop.Web.csproj \
    --configuration Release \
    --output /app/publish \
    /p:UseAppHost=false

FROM ${NGINX_IMAGE} AS final

# Service the Alpine packages that the pinned nginx base still ships unpatched (BusyBox, zlib).
RUN apk upgrade --no-cache busybox busybox-binsh ssl_client zlib

COPY BlazorShop.Presentation/BlazorShop.Web/nginx.conf /etc/nginx/templates/default.conf.template
COPY BlazorShop.Presentation/BlazorShop.Web/nginx-security-headers.conf /etc/nginx/snippets/blazorshop-security-headers.conf
COPY --from=build /app/publish/wwwroot /usr/share/nginx/html

# The nginx template needs this variable to exist; empty keeps the cart cookie host-only.
ENV BLAZORSHOP_CART_COOKIE_DOMAIN=""

EXPOSE 80
