using MDBNavigator.Accounts.Demo;
using MDBNavigator.API.Errors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace MDBNavigator.API.Demo
{
    // For features that are off in the public demo. All guests share one database role, so a view of the server's
    // sessions would show each guest the others' queries. The role claim is in the cookie: no database call. Local mode
    // and ordinary accounts are not guests, so for them this does nothing.
    public class RefuseGuestsAttribute : ActionFilterAttribute
    {
        public const string Message = "Not available in the demo.";

        public override void OnActionExecuting(ActionExecutingContext context)
        {
            if (GuestSessions.IsGuest(context.HttpContext.User))
            {
                context.Result = new ObjectResult(
                    new ErrorResponse(StatusCodes.Status403Forbidden, Message))
                { StatusCode = StatusCodes.Status403Forbidden };
            }
        }
    }
}
