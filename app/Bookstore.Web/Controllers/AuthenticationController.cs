using BobsBookstoreClassic.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;

namespace Bookstore.Web.Controllers
{
    public class AuthenticationController : Controller
    {
        public IActionResult Login(string? redirectUri = null)
        {
            if (string.IsNullOrWhiteSpace(redirectUri)) return RedirectToAction("Index", "Home");
            return Redirect(redirectUri);
        }

        [AllowAnonymous]
        public IActionResult LogOut()
        {
            var authSetting = BookstoreConfiguration.GetSetting("Services/Authentication");
            if (string.IsNullOrEmpty(authSetting))
                authSetting = HttpContext.RequestServices.GetService<IConfiguration>()?.GetValue<string>("Services:Authentication") ?? "local";

            return authSetting == "aws" ? CognitoSignOut() : LocalSignOut();
        }

        private IActionResult LocalSignOut()
        {
            Response.Cookies.Delete("LocalAuthentication");
            return RedirectToAction("Index", "Home");
        }

        private IActionResult CognitoSignOut()
        {
            Response.Cookies.Delete(".AspNetCore.Cookies");

            var domain = BookstoreConfiguration.GetSetting("Authentication/Cognito/CognitoDomain");
            var clientId = BookstoreConfiguration.GetSetting("Authentication/Cognito/LocalClientId");
            var logoutUri = $"{Request.Scheme}://{Request.Host}/";

            return Redirect($"{domain}/logout?client_id={clientId}&logout_uri={logoutUri}");
        }
    }
}
