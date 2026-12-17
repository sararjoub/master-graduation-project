# Google sign-in for new Skill Swap members

## Development setup

1. Open Google Auth Platform in [Google Cloud Console](https://console.cloud.google.com/). Set up Branding and choose the audience. For an External app in Testing, add the Gmail or Google Workspace account used for verification under Test users.
2. Create an OAuth client of type **Web application**. Add **https://localhost:7186/signin-google** as an authorized redirect URI. Use the HTTPS launch profile when starting the app.
3. Open **Manage User Secrets** on the SkillsSwap MVC project in Visual Studio and add both settings to the existing JSON, preserving its other keys.

   ```json
   {
     "Authentication:Google:ClientId": "<OAuth web client ID>",
     "Authentication:Google:ClientSecret": "<OAuth web client secret>"
   }
   ```

4. Restart the Development application. Open [Sign Up](https://localhost:7186/signup.html) or [Login](https://localhost:7186/login.html) and choose **Continue with Google**.

Use an isolated database for test sign-ups. The feature is disabled without both settings and in Defense Demo. Google settings belong in local User Secrets or a deployment secret store. Keep them out of source control and screenshots.

## Smoke check

- Select a verified Gmail or Google Workspace test account with an unused email. Accept the terms and confirm the existing profile setup opens.
- Sign out and use the same Google account again. Confirm the same member profile opens.
- Use a pre-existing local member's verified Google email. Confirm Skills Swap prompts for the usual sign-in method and leaves the existing account untouched.
- Cancel the Google consent screen and confirm you can return to login.

[Microsoft ASP.NET Core Google authentication guide](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/social/google-logins?view=aspnetcore-10.0)
