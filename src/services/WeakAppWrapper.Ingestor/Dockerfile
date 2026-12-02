FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["Directory.Build.props", "Directory.Packages.props", "./"]
COPY ["src/services/WeakAppWrapper.Ingestor/WeakAppWrapper.Ingestor.csproj", "src/services/WeakAppWrapper.Ingestor/"]
COPY ["src/shared/WeakAppWrapper.Contracts/WeakAppWrapper.Contracts.csproj", "src/shared/WeakAppWrapper.Contracts/"]
RUN dotnet restore "src/services/WeakAppWrapper.Ingestor/WeakAppWrapper.Ingestor.csproj"

COPY . .
RUN dotnet publish "src/services/WeakAppWrapper.Ingestor/WeakAppWrapper.Ingestor.csproj" \
    -c Release \
    -o /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .
USER app
ENTRYPOINT ["dotnet", "WeakAppWrapper.Ingestor.dll"]
