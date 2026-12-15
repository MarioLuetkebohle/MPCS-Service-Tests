FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["MpcsTestService/MpcsTestService.csproj", "MpcsTestService/"]
RUN dotnet restore "MpcsTestService/MpcsTestService.csproj"
COPY ["MpcsTestService/", "MpcsTestService/"]
RUN dotnet publish "MpcsTestService/MpcsTestService.csproj" -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080
USER $APP_UID
COPY --from=build --chown=$APP_UID:$APP_UID /app/publish .
ENTRYPOINT ["dotnet", "MpcsTestService.dll"]
