using Amazon.Rekognition;
using Amazon.S3;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using BobsBookstoreClassic.Data;
using Bookstore.Common;
using Bookstore.Data;
using Bookstore.Data.FileServices;
using Bookstore.Data.ImageResizeService;
using Bookstore.Data.ImageValidationServices;
using Bookstore.Data.Repositories;
using Bookstore.Domain;
using Bookstore.Domain.Addresses;
using Bookstore.Domain.Books;
using Bookstore.Domain.Carts;
using Bookstore.Domain.Customers;
using Bookstore.Domain.Offers;
using Bookstore.Domain.Orders;
using Bookstore.Domain.ReferenceData;
using Bookstore.Web.Helpers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using NLog;
using NLog.Web;
using System.Security.Claims;

var logger = LogManager.Setup().LoadConfigurationFromAppSettings().GetCurrentClassLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Initialize BookstoreConfiguration from IConfiguration
    BookstoreConfiguration.Initialize(builder.Configuration);

    // Load AWS SSM parameters if configured
    await LoadAwsConfigurationAsync(builder.Configuration);

    // Logging
    builder.Logging.ClearProviders();
    if (BookstoreConfiguration.GetSetting("Services:LoggingService") == "aws" ||
        BookstoreConfiguration.GetSetting("Services/LoggingService") == "aws")
    {
        builder.Host.UseNLog();
    }
    else
    {
        builder.Logging.AddConsole();
        builder.Logging.AddDebug();
    }

    // MVC
    builder.Services.AddControllersWithViews();
    builder.Services.AddHttpContextAccessor();

    // Database
    var connectionString = BookstoreConfiguration.GetConnectionString("BookstoreDatabaseConnection");
    if (string.IsNullOrEmpty(connectionString))
        connectionString = builder.Configuration.GetConnectionString("BookstoreDatabaseConnection");

    builder.Services.AddDbContext<ApplicationDbContext>(options =>
        options.UseSqlServer(connectionString));

    // Domain services
    builder.Services.AddScoped<IBookService, BookService>();
    builder.Services.AddScoped<IOrderService, OrderService>();
    builder.Services.AddScoped<IReferenceDataService, ReferenceDataService>();
    builder.Services.AddScoped<IOfferService, OfferService>();
    builder.Services.AddScoped<ICustomerService, CustomerService>();
    builder.Services.AddScoped<IAddressService, AddressService>();
    builder.Services.AddScoped<IShoppingCartService, ShoppingCartService>();
    builder.Services.AddScoped<IImageResizeService, ImageResizeService>();

    // Repositories
    builder.Services.AddScoped<ICustomerRepository, CustomerRepository>();
    builder.Services.AddScoped<IAddressRepository, AddressRepository>();
    builder.Services.AddScoped<IBookRepository, BookRepository>();
    builder.Services.AddScoped<IOfferRepository, OfferRepository>();
    builder.Services.AddScoped<IShoppingCartRepository, ShoppingCartRepository>();
    builder.Services.AddScoped<IOrderRepository, OrderRepository>();
    builder.Services.AddScoped<IReferenceDataRepository, ReferenceDataRepository>();
    builder.Services.AddScoped(typeof(IPaginatedList<>), typeof(PaginatedList<>));

    // File service
    var fileServiceSetting = BookstoreConfiguration.GetSetting("Services/FileService");
    if (string.IsNullOrEmpty(fileServiceSetting))
        fileServiceSetting = builder.Configuration["Services:FileService"] ?? "local";

    if (fileServiceSetting == "aws")
    {
        builder.Services.AddSingleton<IAmazonS3, AmazonS3Client>();
        builder.Services.AddScoped<IFileService, S3FileService>();
    }
    else
    {
        builder.Services.AddScoped<IFileService>(sp =>
        {
            var env = sp.GetRequiredService<IWebHostEnvironment>();
            return new LocalFileService(env.WebRootPath ?? env.ContentRootPath);
        });
    }

    // Image validation service
    var imageValidationSetting = BookstoreConfiguration.GetSetting("Services/ImageValidationService");
    if (string.IsNullOrEmpty(imageValidationSetting))
        imageValidationSetting = builder.Configuration["Services:ImageValidationService"] ?? "local";

    if (imageValidationSetting == "aws")
    {
        builder.Services.AddSingleton<IAmazonRekognition, AmazonRekognitionClient>();
        builder.Services.AddScoped<IImageValidationService, RekognitionImageValidationService>();
    }
    else
    {
        builder.Services.AddScoped<IImageValidationService, LocalImageValidationService>();
    }

    // Authentication
    var authSetting = BookstoreConfiguration.GetSetting("Services/Authentication");
    if (string.IsNullOrEmpty(authSetting))
        authSetting = builder.Configuration["Services:Authentication"] ?? "local";

    if (authSetting == "aws")
    {
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
        })
        .AddCookie()
        .AddOpenIdConnect(options =>
        {
            options.ClientId = BookstoreConfiguration.GetSetting("Authentication/Cognito/LocalClientId");
            if (string.IsNullOrEmpty(options.ClientId))
                options.ClientId = builder.Configuration["Authentication:Cognito:LocalClientId"];

            options.MetadataAddress = BookstoreConfiguration.GetSetting("Authentication/Cognito/MetadataAddress");
            if (string.IsNullOrEmpty(options.MetadataAddress))
                options.MetadataAddress = builder.Configuration["Authentication:Cognito:MetadataAddress"] ?? string.Empty;

            options.ResponseType = "code";
            options.UsePkce = true;
            options.Scope.Add("openid");
            options.Scope.Add("profile");
            options.SaveTokens = true;
            options.UseTokenLifetime = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                NameClaimType = "cognito:username",
                RoleClaimType = "cognito:groups"
            };
            options.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProvider = ctx =>
                {
                    ctx.ProtocolMessage.RedirectUri = $"{ctx.Request.Scheme}://{ctx.Request.Host}/signin-oidc";
                    return Task.CompletedTask;
                },
                OnTokenValidated = async ctx =>
                {
                    var service = ctx.HttpContext.RequestServices.GetRequiredService<ICustomerService>();
                    var identity = ctx.Principal?.Identity as ClaimsIdentity;
                    if (identity == null) return;

                    var dto = new CreateOrUpdateCustomerDto(
                        identity.GetSub() ?? string.Empty,
                        identity.Name ?? string.Empty,
                        identity.FindFirst(c => c.Type.Contains("givenname"))?.Value ?? string.Empty,
                        identity.FindFirst(c => c.Type.Contains("surname"))?.Value ?? string.Empty);

                    await service.CreateOrUpdateCustomerAsync(dto);
                }
            };
        });
    }
    else
    {
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie();
        builder.Services.AddScoped<LocalAuthenticationMiddleware>();
    }

    builder.Services.AddAuthorization();

    var app = builder.Build();

    // Seed database
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        BookstoreDbInitializer.Seed(db);
    }

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Home/Error");
    }
    else
    {
        app.UseDeveloperExceptionPage();
    }

    app.UseStaticFiles();
    app.UseRouting();

    if (authSetting == "local")
    {
        app.UseMiddleware<LocalAuthenticationMiddleware>();
    }

    app.UseAuthentication();
    app.UseAuthorization();

    // Area route
    app.MapControllerRoute(
        name: "areas",
        pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}");

    // Default route
    app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}");

    app.Run();
}
catch (Exception ex)
{
    logger.Error(ex, "Application startup failed");
    throw;
}
finally
{
    LogManager.Shutdown();
}

static async Task LoadAwsConfigurationAsync(IConfiguration configuration)
{
    var rootPath = "/" + Constants.AppName;

    if (configuration["Services:Database"] == "aws")
    {
        using var client = new AmazonSimpleSystemsManagementClient();
        var request = new GetParameterRequest { Name = $"{rootPath}/Database/ConnectionStrings/BookstoreDatabaseConnection" };
        var response = await client.GetParameterAsync(request);
        BookstoreConfiguration.AddSetting("ConnectionStrings/BookstoreDatabaseConnection", response.Parameter.Value);
        BookstoreConfiguration.AddConnectionString("BookstoreDatabaseConnection", response.Parameter.Value);
    }

    if (configuration["Services:Authentication"] == "aws")
    {
        using var client = new AmazonSimpleSystemsManagementClient();
        var request = new GetParametersByPathRequest { Path = $"{rootPath}/Authentication/", Recursive = true };
        var response = await client.GetParametersByPathAsync(request);
        foreach (var parameter in response.Parameters)
        {
            BookstoreConfiguration.AddSetting(parameter.Name.Replace($"{rootPath}/", string.Empty), parameter.Value);
        }
    }

    if (configuration["Services:FileService"] == "aws")
    {
        using var client = new AmazonSimpleSystemsManagementClient();
        var request = new GetParametersByPathRequest { Path = $"{rootPath}/Files/", Recursive = true };
        var response = await client.GetParametersByPathAsync(request);
        foreach (var parameter in response.Parameters)
        {
            BookstoreConfiguration.AddSetting(parameter.Name.Replace($"{rootPath}/", string.Empty), parameter.Value);
        }
    }
}
