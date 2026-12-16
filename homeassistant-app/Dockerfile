ARG BUILD_FROM
ARG NEOHUB_IMAGE

# Pull the published NeoHub image so we can copy the app and the .NET runtime
# out of it. NeoHub's image is Debian-based (dotnet/aspnet:8.0), so the app
# below must use a Debian base image for a compatible glibc.
FROM ${NEOHUB_IMAGE} AS neohub

FROM ${BUILD_FROM}

# Copy the .NET runtime and the published app from the NeoHub image.
COPY --from=neohub /usr/share/dotnet /usr/share/dotnet
COPY --from=neohub /app /app
RUN ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet

# NEOHUB_PERSIST_PATH points NeoHub's settings at the add-on's app_config
# directory (mapped to /config), so they survive restarts and updates.
# Invariant globalization avoids needing ICU on the base image.
ENV NEOHUB_PERSIST_PATH=/config \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
    ASPNETCORE_URLS=http://+:8080

WORKDIR /app

# s6-overlay service definitions (see rootfs/).
COPY rootfs /
RUN chmod a+x /etc/s6-overlay/s6-rc.d/neohub/run
