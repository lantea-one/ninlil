# Build the shared UDP resolver (default) or the Ninlil server (target server) from the
# repository root. The server uses the benchmark environment and a fresh data directory.
# The command accepts --listen and --delay-ms. Keep the listener on an isolated network.
# It logs the bound endpoint and cumulative query count to standard output.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS source
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/dotnet/ src/dotnet/

FROM source AS build
RUN dotnet publish src/dotnet/benchmarks/Ninlil.Benchmarks -c Release -o /out \
    -p:RuntimeIdentifiers= -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784 AS environment
WORKDIR /app
RUN mkdir data wwwroot && chown 1654 data
USER 1654

FROM source AS publish-server
RUN dotnet publish src/dotnet/src/Ninlil.Web -c Release -o /out \
    -p:RuntimeIdentifiers= -p:UseAppHost=false -p:NinlilSkipAngularBuild=true

FROM environment AS server
COPY --from=publish-server /out/ ./
ENTRYPOINT ["dotnet", "Ninlil.Web.dll", "--contentRoot=/app/data", "--webroot=/app/wwwroot"]

FROM environment AS resolver
COPY --from=build /out/ ./
EXPOSE 53/udp
ENTRYPOINT ["dotnet", "Ninlil.Benchmarks.dll", "fake-upstream"]
