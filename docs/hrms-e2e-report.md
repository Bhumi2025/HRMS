# HRMS end-to-end review

Date: 26 December 2026. Branch: `fix/hrms-bugs-b01-b11`, including uncommitted changes.

> **Do not push this file while the GitHub repository is public.** It describes security holes that are still open.

## Status after fixes (26 December 2026)

The findings below describe the system **before** the fixes. Current status is in sections 4a and 6a. In short: all functional bugs except F21 and all UI bugs except U18 are fixed in the working tree and ready for a tester. Nothing is committed. The exposed passwords and keys (S1) still need to be changed.

## 1. Verdict

The main screens work and are fast, but the system is **not ready for real employee data or real payroll**. Fix these first:

1. Production passwords and keys are in a public GitHub repository.
2. Several paths let someone log in as another person, or read their salary, files and face data.
3. Payroll produces wrong payslips.
4. Creating a new company fails.

The build has 0 errors and all 118 backend tests pass, so the current tests do not catch these problems. The frontend has no tests.

## 2. How it was tested

- An isolated copy of the backend ran against new local SQL Server databases with seeded demo data. Production was never used.
- API calls were made as Super Admin, Company Admin, HR and Employee, plus calls with no login.
- Browser: Company Admin on desktop and mobile; Employee on mobile.

Each finding is marked **Tested** (reproduced) or **Code** (found by reading, not reproduced).

**Not tested:** real email, Cloudinary, webcam and face matching, GPS, production, load, the Super Admin and HR screens in the browser (API only), dark mode, offboarding through to final settlement, and Indian payroll law compliance.

## 3. How the system works

One API serves many companies. A master database lists the companies, and each company has its own database. The login token says which company and role the user has.

| Flow | Steps | Result |
|---|---|---|
| New company | Super Admin creates company → database is created → admin gets a link → sets password → logs in | **Broken**: setup ends as "Failed" |
| Suspend company | Suspend → users blocked → reactivate → access returns | Works |
| Onboarding | Personal → Job → Salary → Account → Review → employee and login created | Works, with UI issues |
| Attendance | Web, kiosk, QR or face punch → daily record → monthly muster | Works, but the face routes are unsafe |
| Regularization | Request → HR approves → record corrected | Works, but accepts impossible times |
| Leave | Apply → approve → balance reduced → payroll reads it | Works, but validation is weak |
| Payroll | Preview → finalize → payslips → month locked | Lock works; **amounts are wrong and reopen crashes** |
| Offboarding | Start exit → clearance checklist → settlement → login blocked | New login blocked; an old HR session stays open |
| Forgot password | Enter email → "Check Your Email" | **Fake**: nothing is sent |

| Role | Main use |
|---|---|
| Super Admin | Companies, suspension, platform settings |
| Company Admin | Everything inside one company |
| HR Manager | Employees, attendance, leave, payroll, on/offboarding |
| Employee | `/me` pages: attendance, leave, payslips, profile, tasks |

## 4. Security bugs

### Critical

| ID | Bug | Evidence | Location | Fix |
|---|---|---|---|---|
| S1 | Production SQL `sa` password, Gmail password, JWT key and Cloudinary secret are in a public repository | Repo opened without login | `backend/src/Hrms.Api/appsettings.json`, `CloudinaryUploader.cs:23`, `FilesController.cs:115` | Change every secret, make the repo private, clean git history |
| S2 | Any HR Manager account accepts fixed built-in passwords. Using one also replaces the real password | Tested | `AuthService.cs:94` | Remove this code |
| S3 | Super Admin and default HR passwords reset to the published defaults when the API starts | Code | `DatabaseBootstrap.cs:853` | Create once only; never reset |
| S4 | Passwords are saved as plain text, and HR receives them from the employee API | Tested | `TenantDatabaseService.cs:722`, `EmployeeService.cs:804` | Drop the column and field |
| S5 | With no login, anyone can list face data, enroll their own face on any employee, then log in as that employee | Tested | `AttendanceController.cs:134-172` | Require login or a registered kiosk key |
| S6 | With no login, `/api/files/download/*.pdf` returns someone's PDF | Tested | `FilesController.cs:224` | Require login, check owner, reject wildcards |
| S7 | An employee can read a colleague's payslip by changing `employeeId` | Tested | `EmployeeService.cs:708` | Use the ID from the token unless HR |
| S8 | An employee can list everyone's documents and delete another person's | Tested | `PermissionAuthorizationFilter.cs:204` | Check owner on each action |

### High

| ID | Bug | Evidence | Location |
|---|---|---|---|
| S9 | An employee can create leave and regularization requests for a colleague | Tested | Leave and attendance services |
| S10 | An employee can read others' attendance, leave and tasks, and the company payroll total | Tested | Permission filter |
| S11 | An offboarded HR user's existing session still reads salaries | Tested | `PermissionAuthorizationFilter.cs:106` |
| S12 | Someone can be clocked in with only an employee code, with no login or face | Tested | Face punch route |
| S13 | No login limit: 15 wrong passwords in a row were allowed | Tested | Login route |
| S14 | Weak passwords such as `password` are accepted at activation | Tested | `AuthDtos.cs` |
| S15 | Changing a password does not end older sessions | Tested | Token handling |
| S16 | A job title containing the letters "hr" gives HR Manager access (even "T**hr**ead Operator") | Code | `DatabaseBootstrap.cs:1002` |
| S17 | The default local setup connects to production and changes its schema and data at startup. Tests run from the real repo may also reach that server | Code | `DatabaseBootstrap.cs`, `RealHttpPipelineSecurityTests.cs:24` |

### Medium

- CORS trusts any domain ending in `aviquon.com`, including `evilaviquon.com` (`Program.cs:186`). Code.
- Swagger is public in every environment. Tested in Development.
- Face templates are stored in browser local storage. Code.
- Package alerts: one critical and one high in the frontend, one high in the backend (`Microsoft.Bcl.Cryptography`).

## 4a. Security fix status (26 December 2026)

Fixed in the working tree, not committed. Checked with 136 automated tests (18 new, in `SecurityHardeningTests.cs`) and by repeating the attacks on an isolated local copy. A tester's retest is still needed.

| ID | Status |
|---|---|
| S1 | **Partly fixed.** Secrets moved from `appsettings.json` and code to `backend/src/Hrms.Api/.env`, which Git ignores. They are still in Git history: change all of them, make the repo private and clean the history |
| S2-S16 | Fixed |
| S17 | **Partly fixed.** Tests can no longer load `.env`. Local runs now use the local SQL Server. The production settings are kept in the Git-ignored `.env.production.backup` |
| CORS, Swagger | Fixed. Swagger is off in Production unless `Swagger:Enabled` is true |
| Face templates in browser storage | Fixed. Old copies are removed when the app opens |
| Package alerts | Fixed for shipped code (`jspdf`, `Microsoft.Bcl.Cryptography`). Build tools (Vite, Angular CLI) still need an update |

Also found and fixed:

- An employee could change their own salary, job title and department through `PUT /api/employees/me`.
- An employee could list all support tickets and assets.
- "Clear all" notifications by an employee deleted shared HR notifications for everyone.

## 5. Functional bugs

### Critical

| ID | Bug | Evidence | Location |
|---|---|---|---|
| F1 | A new company ends as "Failed" with no admin; its pages return 500. It worked only after an API restart and a retry. The table setup SQL exists in two places that no longer match | Tested | `TenantDatabaseService.cs:101`, `DatabaseBootstrap.cs` |
| F2 | On a brand-new database, the employee list returns 500 until the API is started a second time | Tested | `DatabaseBootstrap.cs` |
| F3 | Payslips do not add up. Example: basic 32,500, allowances 0, deductions 11,375, net **53,625**. Allowances are paid but not recorded | Tested | `PayrollService.cs:554` |
| F4 | Fixed-amount deductions vanish on finalize. Preview net was 84,500; the final payslip was 85,000 | Tested | `PayrollService.cs:529-530` |
| F5 | No joining-date check. An employee joining 1 December was paid 62,000 for September; one joining 28 September got the full month | Tested | `PayrollService.cs` |
| F6 | Absence is ignored. A month with no attendance records still paid everyone in full | Tested | `PayrollService.cs` |
| F7 | Reopening a finalized payroll returns 500 | Tested | `PayrollService.cs:650` |
| F8 | If one employee has two approved leaves on the same day, the **dashboard and attendance overview return 500 for the whole company** | Tested | `DashboardService.cs:787`, `AttendanceService.cs:1737`, `2519` |

F8 is likely in real use because the system also allows duplicate leave requests (F9).

### High and medium

| ID | Bug | Evidence |
|---|---|---|
| F9 | Overlapping leave can be requested and approved | Tested |
| F10 | One unpaid week cuts 7 days instead of 5 (11,375 instead of 8,125) | Tested |
| F11 | Paid leave is deducted if its reason contains the word "unpaid" (`PayrollService.cs:94`) | Tested |
| F12 | Leave in 2020 is accepted, and a Saturday–Sunday leave uses 2 days | Tested |
| F13 | Half-day leave cannot be requested, though the database has a field for it | Code |
| F14 | Regularization is accepted for a future date with out-time before in-time | Tested |
| F15 | Manual attendance is accepted for 2010, before the employee joined | Tested |
| F16 | Two payroll runs sent together: one succeeds, the other returns 500 instead of a clear message. No duplicate was created | Tested |
| F17 | Retrying company setup can rewrite payslips for codes EMP-1001 to EMP-1006, using demo values (`TenantDatabaseService.cs:221`) | Code |
| F18 | The office location is hardcoded for every company (`AttendanceService.cs:2364`) | Code |
| F19 | ERP "Sync Now" contacts nothing. It marks failed systems "Connected" and reports success (`ErpAndReportServices.cs:30-56`) | Code |
| F20 | Dashboard lateness uses a fixed 09:15, ignoring shift times (`DashboardService.cs:839`), so evening-shift staff can show wrongly | Code |
| F21 | PF, ESI, professional tax and TDS are not calculated | Code |

## 6. UI bugs

| ID | Priority | Screen | Bug |
|---|---|---|---|
| U1 | Critical | Forgot Password | Says a link was sent, but makes no server call. "Resend" is fake too |
| U2 | High | All | An expired session is not detected. The page stays open with failed or empty data instead of going to login |
| U3 | High | Dashboards | Server errors show as "0 staff" and "0%", which looks like real data |
| U4 | High | Approvals | "Approve All" runs immediately with no confirmation |
| U5 | High | Onboarding | Says the welcome email was sent even when email is turned off |
| U6 | High | Dashboard | On a week off, staff show as "Absent – Unplanned"; the Attendance page shows 0 absent |
| U7 | High | Payroll | Totals show deductions of ₹0 for a run that had 13,250 |
| U8 | High | Employee payroll | Shows `$` while payslips show `₹` (`emp-payroll.component.ts:154`) |
| U9 | High | Employee dashboard | "Days Absent 0" while My Attendance says 14 for the same month |
| U10 | Medium | Employee dashboard | "Leave Balance 128 days" includes 90 maternity and 5 paternity days |
| U11 | Medium | Employee dashboard | Says no upcoming holidays; employees are not allowed to load holidays |
| U12 | Medium | Onboarding | Male, Married and O+ are preselected, so wrong data is easily saved |
| U13 | Medium | Onboarding | Placeholders mix US and Dubai examples with Indian phone and IFSC rules |
| U14 | Medium | Onboarding | The form scrolls inside a small inner box |
| U15 | Medium | Employees, Leave, Approvals, Settings | Icon buttons have no name for screen readers: 19, 28, 26 and 14 on those pages |
| U16 | Medium | Company, Settings (mobile) | Some tabs run past the screen edge |
| U17 | Low | Several | Four different date formats |
| U18 | Low | Sidebar | More than 14 items, so it needs scrolling |

## 6a. Functional and UI fix status (26 December 2026)

Checked with 158 automated tests and by repeating the main flows on an isolated local copy, including a new company, payroll run, reopen and re-run. A tester's retest is still needed.

| ID | Status |
|---|---|
| F1-F20 | Fixed |
| F21 (PF, ESI, professional tax, TDS) | **Open.** Needs rules confirmed by an accountant |
| U1-U17 | Fixed |
| U18 (long sidebar) | Left as it is, low priority |

Not tested: real email delivery, webcam and face matching, GPS on a phone, production data, and offboarding through to final settlement in the browser.

**Behaviour to confirm**

- Days marked Absent are always deducted. Working days with no attendance record are deducted only if HR ticks the box when running payroll.
- Staff who join or leave during a month are paid for the days they were employed.
- Employees can request leave up to 30 days back.
- Existing companies keep the old office location until it is changed in Company Profile. New companies have no distance check until a location is set.
- Password reset links last 1 hour and work once.

**Still to do**

- Payslips made before these fixes keep their old figures, and some do not add up. Reopen and re-run those months if they need correcting.
- Loans is unfinished: its screen exists, but the server refuses its data for every role.

## 7. What works well

- One company could not read another's employees, even with a forged company header.
- Suspending a company blocked both login and open sessions; reactivation restored access.
- A finalized payroll month blocks attendance changes.
- Employees are blocked from HR pages, employee lists, payroll runs and roles.
- Duplicate departments, and deleting a department in use, are rejected.
- Onboarding validation is clear, and the wizard completes.
- No page scrolled sideways at 375 px.
- Nine main API calls took 5–20 ms with the small demo data.

## 8. What to improve

**Code**
- Keep table setup in one place: proper EF migrations.
- Check record ownership in one shared place instead of a list of allowed URLs.
- Split very large files: `attendance.component.ts` (4,579 lines), `company.component.ts` (3,568), `onboarding.component.ts` (2,767).
- Remove or finish unused screens (documents, loans, support) and the fake ERP page.
- Add tests for salary totals, employee-to-employee access, new company setup and the main browser flows.

**Product**
- Payslip with separate earnings and deductions, plus Indian statutory deductions.
- Pay based on attendance, joining date and leaving date.
- Per-company office locations, weekly offs and holidays.
- Half-day leave, and a holiday calendar for employees.
- An audit log for salary, role and approval changes.

## 9. Fix order

| Step | Fix |
|---|---|
| 1. Immediately | S1: change secrets and make the repo private. Then S2–S8 |
| 2. Before running payroll | F3–F7, F10, F11 |
| 3. Before adding a company | F1, F2, F17 |
| 4. Next | F8, F9, U1–U9, S9–S17 |
| 5. Later | Remaining UI items, large files, new features |

## 10. Bug tracker impact

- **C12 (finalize payroll)**: the reopen and payslip errors (F3, F4, F7) are fixed. It needs a tester's retest before Done.
- **B01 (suspend company)** passed at API level. It still needs a tester's retest.
