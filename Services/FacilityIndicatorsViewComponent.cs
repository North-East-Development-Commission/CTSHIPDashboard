using CTSHIPDashboard.Data;
using Microsoft.AspNetCore.Mvc;

namespace CTSHIPDashboard.Services;

public class FacilityIndicatorsViewComponent(ApplicationDbContext db, IConfiguration config) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(IndicatorScope scope, bool expanded = false)
    {
        int threshold = Math.Clamp(config.GetValue("Reporting:SatisfactionThreshold", 8), 1, 10);
        var model = await FacilityIndicatorService.BuildAsync(db, scope,
            Request.Query["kpiMonth"].ToString(), threshold, HttpContext.RequestAborted);
        ViewData["Expanded"] = expanded;
        return View(model);
    }
}
