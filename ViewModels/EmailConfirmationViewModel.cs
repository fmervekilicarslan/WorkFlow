using System.ComponentModel.DataAnnotations;

namespace WorkFlow.Mvc.ViewModels;

public sealed class EmailConfirmationViewModel
{
    [Required(ErrorMessage = "E-posta adresinizi girin.")]
    [EmailAddress(ErrorMessage = "Geçerli bir e-posta adresi girin.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;
}
