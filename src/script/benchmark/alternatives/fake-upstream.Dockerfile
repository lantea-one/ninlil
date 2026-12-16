# Build from the repository root and run the shared UDP resolver for local DNS benchmarks.
# The command accepts --listen and --delay-ms. Keep the listener on an isolated network.
# It logs the bound endpoint and cumulative query count to standard output.
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/dotnet/ src/dotnet/
RUN dotnet publish src/dotnet/benchmarks/Ninlil.Benchmarks -c Release -o /out \
    -p:RuntimeIdentifiers= -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784
WORKDIR /app
COPY --from=build /out/ ./
USER 1654
EXPOSE 53/udp
ENTRYPOINT ["dotnet", "Ninlil.Benchmarks.dll", "fake-upstream"]
