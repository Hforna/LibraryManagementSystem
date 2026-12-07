using LibraryApp.Api.Middlewares;
using LibraryApp.Application;
using LibraryApp.Domain.Constants;
using LibraryApp.Domain.Entities;
using LibraryApp.Domain.Services;
using LibraryApp.Infrastructure;
using LibraryApp.Infrastructure.Context;
using LibraryApp.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    var xmlFilename = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFilename);
    options.IncludeXmlComments(xmlPath);
});
builder.Services.AddRouting(d => d.LowercaseUrls = true);

builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApplication(builder.Configuration);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
.AddJwtBearer(jwtOptions =>
{
    var @params = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration.GetValue<string>("services:jwt:signKey")!)),
        ValidateLifetime = true
    };
    if (!builder.Environment.IsDevelopment())
    {
        @params.ValidateIssuer = true;
        @params.ValidIssuer = builder.Configuration.GetValue<string>("services:jwt:issuer");
        @params.ValidateAudience = true;
        @params.ValidAudience = builder.Configuration.GetValue<string>("services:jwt:audience");
    }

    jwtOptions.TokenValidationParameters = @params;
});

builder.Services.AddCors(d => d.AddPolicy("allowAny", d => d.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddAuthentication(opt =>
{
    opt.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    opt.DefaultChallengeScheme = GoogleDefaults.AuthenticationScheme;
}).AddCookie()
.AddGoogle(cfg =>
{
    cfg.ClientSecret = builder.Configuration.GetValue<string>("services:oauth:google:clientSecret")!;
    cfg.ClientId = builder.Configuration.GetValue<string>("services:oauth:google:clientId")!;
    cfg.CallbackPath = "/api/login/signin-google";
});

builder.Services.AddHttpContextAccessor();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseDefaultFiles();
app.UseStaticFiles();

using (var scope = app.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<DataContext>();
    dbContext.Database.Migrate();

    // Garante que os papéis padrão (Student, Admin) existam antes de qualquer cadastro de usuário
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<Role>>();
    foreach (var roleName in new[] { Roles.Student, Roles.Admin })
    {
        if (!await roleManager.RoleExistsAsync(roleName))
            await roleManager.CreateAsync(new Role(roleName));
    }

    // Garante que as categorias padrão existam (não há tela nem endpoint para criá-las)
    var defaultCategories = new[] { "Matemática", "Física", "Biologia", "História", "Português" };
    var existingCategories = await dbContext.Categories.Select(c => c.Name).ToListAsync();
    var missingCategories = defaultCategories
        .Where(name => !existingCategories.Contains(name, StringComparer.OrdinalIgnoreCase))
        .Select(name => new Category { Name = name })
        .ToList();

    if (missingCategories.Count > 0)
    {
        dbContext.Categories.AddRange(missingCategories);
        await dbContext.SaveChangesAsync();
    }

    // Cria o primeiro administrador a partir das variáveis services:admin:* quando o banco ainda não tem nenhum,
    // já que contas só podem ser criadas por um administrador
    var adminEmail = app.Configuration.GetValue<string>("services:admin:email");
    var adminUserName = app.Configuration.GetValue<string>("services:admin:userName");
    var adminPassword = app.Configuration.GetValue<string>("services:admin:password");

    if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminUserName) && !string.IsNullOrWhiteSpace(adminPassword))
    {
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var existingAdmins = await userManager.GetUsersInRoleAsync(Roles.Admin);

        if (existingAdmins.Count == 0 && await userManager.FindByEmailAsync(adminEmail) is null)
        {
            var passwordCryptography = scope.ServiceProvider.GetRequiredService<IPasswordCryptography>();
            var admin = new User
            {
                Email = adminEmail,
                UserName = adminUserName,
                EmailConfirmed = true,
                PasswordHash = passwordCryptography.Encrypt(adminPassword)
            };

            var result = await userManager.CreateAsync(admin);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(admin, Roles.Admin);
                app.Logger.LogInformation("Administrador inicial {Email} criado", adminEmail);
            }
            else
            {
                app.Logger.LogError("Não foi possível criar o administrador inicial: {Errors}",
                    string.Join(", ", result.Errors.Select(e => e.Description)));
            }
        }
    }
}


//Redirect automatically http requests to https requests
app.UseHttpsRedirection();

app.UseAuthentication();

app.UseCors("allowAny");

app.UseAuthorization();

app.UseMiddleware<GlobalExceptionHandler>();

app.MapControllers();

app.Run();