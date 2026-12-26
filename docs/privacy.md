# Privacy notice for crash reports and logs

GitHub Downloader sends crash reports and logs **only if you choose so**. It asks at the first start, and nothing is sent before you answer.

## Who is responsible

Tobias Hofinger, Austria
E-mail: [github.flashy834@passmail.net](mailto:github.flashy834@passmail.net)

This applies to the built-in Crashdesk server. If you enter another Crashdesk server in the settings, whoever runs that server is responsible, and I receive nothing.

## What is sent

**Crash reports** contain the error, where in the program it happened, the app version, how long the app had been running, your operating system and a random number for the report. The error text can contain file paths and names.

**Logs** are only sent if you choose "crash reports and logs". They show what the app did and contain:

- repository, file and folder names, and the output of package managers
- user names of this computer
- for the web UI: the user names and IP addresses of people who log in or whose account is not allowed to, the IP addresses of other failed logins, and this computer's own network addresses
- the app version, your operating system and a random ID of this installation

The current log is sent from its start, including what was logged before you agreed. The computer name in the log's header is left out, and the home folder of the account the app runs as is shown as `~`. The app does not log passwords or your access tokens.

**When anything is sent**, the web server also logs the IP address it came from, the time and the address that was requested. For log files, that address contains the installation ID and the file name.

## Why, and on what legal basis

The data is used to find and fix errors in GitHub Downloader, and for nothing else. The web server's log is also used to protect the server against attacks.

- **Your crash reports and logs:** your consent (Art. 6(1)(a) GDPR and the national rules under Art. 5(3) of the ePrivacy Directive, in Austria § 165(3) TKG 2021).
- **Data about other people** in the logs of a computer whose web UI they use, **and the web server's log:** legitimate interests (Art. 6(1)(f) GDPR), which are finding errors and keeping the server secure.

If other people use the web UI on your computer or server, tell them about this notice before you turn logs on.

## Who receives it

I run the Crashdesk server myself, in Austria. The data is not sold or passed on, and not sent to countries outside the EU by the server. The server may send me an e-mail alert with the text of an error or log line; my e-mail provider then processes that e-mail for me.

## How long it is kept

- Crash reports and logs are deleted after 90 days.
- The web server's logs are deleted after 12 weeks at the latest.
- Reports that could not be sent yet stay on your computer for up to 30 days.

## Your rights

You can **withdraw your consent at any time**: choose "Nothing" in the settings (desktop app or web UI), or run `ghd crash-reports off`. What was sent before stays lawful.

You can also ask me for access to your data, for its correction or deletion, to restrict its use, or for a copy to take elsewhere. You can object to processing that is based on legitimate interests. An e-mail is enough. So that I can find your data, include:

- for logs, the **installation ID**. The settings show it, and so does `ghd crash-reports`.
- for crash reports, roughly when the error happened and the app version. They carry no installation ID, so I may not be able to tell which ones are yours.

You can complain to a data protection authority, for example the one where you live or work. The one responsible for me is the [Österreichische Datenschutzbehörde](https://www.dsb.gv.at).

You do not have to provide any of this data. The app works the same without it. No automated decisions are made with it.

## Other connections

The app loads repository information and downloads directly from the servers of the repositories you add: GitHub, GitLab, Gitea or Forgejo, or a server of your own. Release files can be on other servers that the project links to. Each of these servers receives your IP address then, and the first ones also your access token if you saved one for them. Their own privacy policies apply to that, for example [GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-privacy-statement); I do not receive this data.
