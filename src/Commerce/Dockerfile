# nopCommerce as a headless commerce backend. Only the JSON endpoints of the Misc.Headless plugin are used by the API
# (see README "Commerce"); the nopCommerce admin at /admin stays available for editors.
ARG NOP_VERSION=release-4.90.8

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG NOP_VERSION
RUN git clone --depth 1 --branch "$NOP_VERSION" https://github.com/nopSolutions/nopCommerce /nop
WORKDIR /nop/src

# nopCommerce itself, before the plugin so this layer stays cached while the plugin changes. Of the bundled plugins
# none is built: the installer installs whatever is in Plugins/, and checkout needs only ours (no shipping, no tax).
RUN dotnet build Presentation/Nop.Web/Nop.Web.csproj -c Release

COPY Nop.Plugin.Misc.Headless Plugins/Nop.Plugin.Misc.Headless
RUN dotnet build Plugins/Nop.Plugin.Misc.Headless/Nop.Plugin.Misc.Headless.csproj -c Release \
    && dotnet publish Presentation/Nop.Web/Nop.Web.csproj -c Release --no-build -o /app/published \
    && mkdir -p /app/published/logs /app/published/bin

FROM mcr.microsoft.com/dotnet/aspnet:9.0
# curl for the entrypoint's install and seed calls. Images go through SkiaSharp (bundled native library), so nop 4.90
# needs no libgdiplus.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app/published .
COPY entrypoint.sh /usr/local/bin/commerce-entrypoint
RUN chmod +x /usr/local/bin/commerce-entrypoint

ENV ASPNETCORE_URLS=http://+:80
EXPOSE 80
ENTRYPOINT ["commerce-entrypoint"]
