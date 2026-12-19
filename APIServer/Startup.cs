/*
    Myna API Server
    Copyright (C) 2020-2026 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using APIServer.Appointment;
using APIServer.Backgammon;
using APIServer.Chess;
using APIServer.Database;
using APIServer.Diary;
using APIServer.Document;
using APIServer.HighScore;
using APIServer.Notes;
using APIServer.PwdMan;
using APIServer.Skat;
using APIServer.Weather;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using System;
using System.Text;

namespace APIServer
{
    public class Startup
    {
        public Startup(IConfiguration configuration)
        {
            Configuration = configuration;
        }

        public IConfiguration Configuration { get; }

        // This method gets called by the runtime. Use this method to add services to the container.
        public void ConfigureServices(IServiceCollection services)
        {
            var postgresConnection = Configuration.GetValue<string>("PostgresConnection");
            var postgresPassword = Environment.GetEnvironmentVariable("POSTGRES_PASSWORD");
            if (!string.IsNullOrWhiteSpace(postgresConnection) && !string.IsNullOrWhiteSpace(postgresPassword))
            {
                var builder = new NpgsqlConnectionStringBuilder(postgresConnection)
                {
                    Password = postgresPassword
                };
                postgresConnection = builder.ConnectionString;
            }
            services.AddControllers();
            // scoped
            services.AddDbContext<DbPostgresContext>(builder => builder.UseNpgsql(postgresConnection));
            services.AddScoped<IPwdManService, PwdManService>();
            services.AddScoped<PasskeyRegistrationService>();
            services.AddScoped<PasskeyFidoFactory>();
            services.AddScoped<IHighScoreService, HighScoreService>();
            services.AddScoped<IDiaryService, DiaryService>();
            services.AddScoped<INotesService, NotesService>();
            services.AddScoped<IDocumentService, DocumentService>();
            services.AddScoped<IAppointmentService, AppointmentService>();
            services.AddHttpClient<IWeatherService, WeatherService>()
                .ConfigurePrimaryHttpMessageHandler(() => new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
                .RemoveAllLoggers();
            // singletons
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<GameLongPoll>();
            services.AddSingleton<PasskeyRegistrationStore>();
            services.AddSingleton<PasskeyAuthenticationStore>();
            services.AddSingleton<WeatherCache>();
            services.AddSingleton<WeatherRateLimiter>();
            services.AddSingleton<ISkatService, SkatService>();
            services.AddSingleton<IChessService, ChessService>();
            services.AddSingleton<IBackgammonService, BackgammonService>();
            // enable cshtml pages
            services.AddRazorPages();
            // all urls lower case
            services.AddRouting(options => options.LowercaseUrls = true);
        }

        // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
        public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
        {
            _ = app.Use(async (context, next) =>
            {
                var csp = new StringBuilder();
                csp.Append("default-src 'self'");
                if (env.IsDevelopment())
                {
                    csp.Append(" ws://localhost:*");
                    csp.Append(" http://localhost:*");
                }
                csp.Append(";script-src 'self';img-src 'self';");
                context.Response.Headers.Append("Content-Security-Policy", csp.ToString());
                await next();
            });

            app.UseForwardedHeaders(new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
            });

            app.UseExceptionHandler("/error");

            var provider = new FileExtensionContentTypeProvider();
            provider.Mappings[".apk"] = "application/vnd.android.package-archive";
            app.UseDefaultFiles();
            app.UseStaticFiles(new StaticFileOptions
            {
                ContentTypeProvider = provider
            });

            app.UseRouting();

            app.UseAuthorization();

            app.UseEndpoints(endpoints =>
            {
                endpoints.MapControllers();
                endpoints.MapRazorPages();
            });
        }
    }
}
