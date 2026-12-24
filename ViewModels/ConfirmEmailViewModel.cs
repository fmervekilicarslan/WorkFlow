using System.ComponentModel.DataAnnotations;

namespace WorkFlow.Mvc.ViewModels;

public sealed class ConfirmEmailViewModel
{
    [Required, StringLength(450)] public string UserId { get; set; } = string.Empty;
    [Required, StringLength(4096)] public string Token { get; set; } = string.Empty;
    [Required(ErrorMessage = "Hesabınızın parolasını girin.")]
    [StringLength(128), DataType(DataType.Password)] public string Password { get; set; } = string.Empty;
}
