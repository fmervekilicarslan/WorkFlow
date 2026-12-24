using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WorkFlow.Mvc.Interfaces;
using Microsoft.AspNetCore.Identity;
using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Controllers;

[Authorize]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class InvitationsController(ICollaborationService collaboration, UserManager<ApplicationUser> users) : Controller
{
    [HttpGet] public IActionResult Index() => View(collaboration.GetMyInvitations());
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Accept(Guid id)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) return Challenge();
        if (!user.EmailConfirmed)
        {
            TempData["Error"] = "Proje davetini kabul etmeden önce e-posta adresinizi doğrulayın.";
            return RedirectToAction("VerifyEmail", "Account");
        }
        return Respond(id, true);
    }
    [HttpPost, ValidateAntiForgeryToken] public IActionResult Reject(Guid id) => Respond(id, false);

    private IActionResult Respond(Guid id, bool accept)
    {
        if (!collaboration.Respond(id, accept)) return NotFound();
        TempData["Success"] = accept ? "Proje daveti kabul edildi." : "Proje daveti reddedildi.";
        return RedirectToAction(nameof(Index));
    }
}
