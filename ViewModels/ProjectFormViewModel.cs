using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace WorkFlow.Mvc.ViewModels;

public sealed class ProjectFormViewModel
{
    [BindNever] public Guid Id { get; set; }
    [BindNever] public string? TaskCodePrefix { get; set; }

    [Required(ErrorMessage = "Proje adı boş bırakılamaz.")]
    [StringLength(120, ErrorMessage = "Proje adı en fazla 120 karakter olabilir.")]
    public string Name { get; set; } = string.Empty;

    [StringLength(1000, ErrorMessage = "Açıklama en fazla 1000 karakter olabilir.")]
    public string? Description { get; set; }

    [Required(ErrorMessage = "Proje kodu boş bırakılamaz.")]
    [RegularExpression("^[A-Za-z][A-Za-z0-9]{1,31}$", ErrorMessage = "Proje kodu harfle başlamalı ve 2–32 harf veya rakam içermelidir.")]
    public string Code { get; set; } = string.Empty;

    [Required(ErrorMessage = "Bir proje rengi seçin.")]
    [RegularExpression("^#[0-9A-Fa-f]{6}$", ErrorMessage = "Geçerli bir proje rengi seçin.")]
    public string Color { get; set; } = "#6D4AFF";

    [Required(ErrorMessage = "Bir proje simgesi seçin.")]
    public string Icon { get; set; } = "folder";
}
