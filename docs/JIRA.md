# Task board with Jira

The **Task board** widget can show your Jira Cloud issues: the ones that are assigned to you and not done, by due date,
overdue ones first in red, each with its key, status and priority.

It is read-only. The agent only reads; it never creates, changes, moves or comments on anything in Jira. Jira Data Center
and Jira Server are not supported.

## Set it up

1. Open [id.atlassian.com/manage-profile/security/api-tokens](https://id.atlassian.com/manage-profile/security/api-tokens)
   and press **Create API token with scopes**. Give it a name and an end date (365 days at most), choose **Jira**, and tick
   only the scope `read:jira-work`. Copy the token: Atlassian shows it only once.
2. In **Settings › General › Jira**, turn on **Connect Jira Cloud** and enter:
   - the **site address**, `https://your-name.atlassian.net`. If you open Jira at an address of your company, use the
     `atlassian.net` one the site also has;
   - the **account email** you sign in to Atlassian with;
   - the **token**. Leave **The token has scopes** on.
3. Save, add a **Task board** widget (Web & data) to a page, and set its **Source** to **Jira**.

A token made with the plain **Create API token** button works too: turn **The token has scopes** off for it. Such a token
can do everything your account can, so the one with scopes is the better choice. Atlassian takes the two kinds at different
addresses, which is why the agent has to know: with the switch in the wrong position the token is refused, or the list stays
empty.

## What it reads, and what reaches the phone

- Every 5 minutes, only while Jira is on and a Task board widget with Jira as its source is on an enabled page, the agent
  sends one fixed search with `GET`: `assignee = currentUser() AND statusCategory != Done`. It asks for the summary, status,
  priority and due date only, and reads at most 200 issues in at most 5 requests. One reading serves every phone.
- A token with scopes goes to `api.atlassian.com`; the agent first asks your site for its id
  (`/_edge/tenant_info`), without the token. A token without scopes goes to your site. Nothing else ever gets it: the address
  must be `https` on `atlassian.net`, and redirects are not followed.
- The token is write-only: the settings page never shows it again, and it never reaches the phone, the log or an error
  message. With another site address the saved token is dropped, so enter it again.
- The phone gets, for each issue: the key, summary, status, priority and due date. Never the description, comments, other
  people, the site's address or your email.
- After Jira refuses the token, the issues leave the phone and nothing is asked again until you change the token, the email,
  the site or the switch (or restart the agent). After any other failure the agent tries again 1 minute later, then after 2,
  4, 8 and 15 minutes, or later when Jira asks for it (a day at most).

## Open an issue on the PC

**Open issues on the PC** (off by default) is an option of each widget: a tap opens the issue in the computer's browser. The
phone sends only the issue's key and a random id of the list it is on; the agent opens it only if that widget's option is on, the
list is still the current one and the issue is in it. After a change of the site, a tap on the old list opens nothing.

## Turning it off

Before you go back to a PhoneBox version without Jira, remove the widget or choose another source for it: an older version
does not know this source and takes the widget for a Trello board.

Turn off **Connect Jira Cloud**, remove the token, or remove the widget. The previous token stays in `config.json.bak` until
the next save, so to retire a token, revoke it on the Atlassian page above.
