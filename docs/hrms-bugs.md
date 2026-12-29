# HRMS bug and change list

Rules: fix one ID at a time. Check this list before reporting anything new. Mark Done only after a test passes and a tester has retested.

## Bugs (fix in this order)

| ID | Area | Problem | Status |
|---|---|---|---|
| B01 | Company panel | Suspending a company has no effect | Ready for testing |
| B02 | Attendance | Day calculation is wrong | Ready for testing |
| B03 | Attendance | Cannot add attendance manually | Ready for testing |
| B04 | Onboarding | Shift mismatch / conflict | Ready for testing |
| B05 | Onboarding | Designation conflict | Ready for testing |
| B06 | Onboarding | Date validation | Ready for testing |
| B07 | Onboarding | Department validation | Ready for testing |
| B08 | Company panel | Cannot add company logo | Ready for testing |
| B09 | All forms | "Save password" popup opens when adding or updating details (including designation and department) | Ready for testing |
| B10 | Navigation | Fix navigation (which screen?) — Blocked: Please specify which screen/menu item has broken navigation and the expected target route/behavior. | Blocked |
| B11 | Attendance | Adjust spacing | Ready for testing |

## Changes and new features (after urgent bugs)

| ID | Area | Change | Status |
|---|---|---|---|
| C01 | Activate email account | Add eye (show password) option | Ready for testing |
| C02 | Holidays | Remove from Company and add on Leave page; create individually and assign automatically | Ready for testing |
| C03 | Holidays / week off | Support a regular "3rd week" off (confirm meaning) | Ready for testing |
| C04 | Onboarding | Designation as dropdown | Ready for testing |
| C05 | Onboarding | Shift time linked to payroll group (confirm meaning) | Ready for testing |
| C06 | Onboarding | Probation period, with message when completed | Ready for testing |
| C07 | Employee | Change employee table format | Ready for testing |
| C08 | Employee | Mobile punch not allowed by default | Ready for testing |
| C09 | Approval | Give mobile access to a particular person | Ready for testing |
| C10 | Profile | Move the button to the bottom of the page (which button?) | Blocked |
| C11 | Payroll | Payroll groups with deductions as amount or % | Ready for testing |
| C12 | Payroll | Finalize payroll after month end, then download payslip | Ready for testing |
| C13 | Offboarding | Dropdown: Left, Inactive, Terminated | Ready for testing |
| C14 | Offboarding | Clearance checklist with status update | Ready for testing |
| C15 | Reports | Add payroll report and attendance muster report (confirm) | Ready for testing |

## Professional standard: done when

These are recommended behaviours. Confirm they match your company policy.

| IDs | Done when |
|---|---|
| B01 | A suspended company's users cannot log in or call the API, open sessions end, data is kept, and reactivation restores access |
| B02, B03 | Days follow shift, holidays, week off, leave and half day; manual entry needs a reason, permission and history; locked payroll months cannot be edited |
| B04, B05, C04, C05 | Shift and designation come from one master list; inactive ones cannot be selected |
| B06, B07 | Checked on server and screen; joining and probation dates are in a valid order; department is active and belongs to that company |
| B08 | Allowed file types and size are checked, and each company sees only its own logo |
| B09, C01 | Non-login forms do not trigger password saving; the eye button shows and hides the password |
| C02, C03 | One holiday calendar per year and location; week off rules are set per shift or group |
| C06 to C10 | Probation reminder goes to HR and manager; mobile punch is off until approved, and each change is logged |
| C11, C12 | Salary rules have effective dates; flow is draft, review, finalize, then payslip; finalized payroll cannot change silently |
| C13, C14 | Exit records last working day and reason; access is removed; clearance is complete before final settlement |

For every item: check role permissions on the server, keep each company's data separate, and record who changed what and when.

For payroll in India, have an accountant confirm PF, ESI, professional tax and TDS rules.

## Confirm before building

- C02: move holidays to the Leave page, and should assignment be automatic?
- C06: notification, dashboard message, or both? Is probation 60 days?
- One Gujarati line under Attendance is crossed out in the notebook, so it is not listed.

## Findings from the end-to-end review

Details are in [hrms-e2e-report.md](hrms-e2e-report.md). Mark Done only after a tester has retested.

| IDs | Area | Status |
|---|---|---|
| F1 to F20 | Payroll, leave, attendance, company setup | Ready for testing |
| F21 | PF, ESI, professional tax, TDS | Open: needs accountant-confirmed rules |
| U1 to U17 | Screens | Ready for testing |
| U18 | Long sidebar | Open, low priority |
| S1 | Exposed passwords and keys | Open: change them, make the repo private, clean the history |
| S2 to S17 | Security | Ready for testing |

## Notebook recheck (26 December 2026)

Each notebook item was checked again. These four had been marked ready too early and are now fixed:

| ID | What was wrong | Status |
|---|---|---|
| B09 | Profile pages used a real password box, and a hidden one was on every page | Ready for testing: confirm in Chrome with a saved login |
| C02 | Dashboard holiday links opened an empty Company page | Ready for testing |
| C03 | Payroll ignored the days off set on the shift, such as the 3rd Saturday | Ready for testing |
| C14 | The clearance checklist could not be saved from the screen | Ready for testing |

Still unclear: B10 (was it the holiday links?) and C10 (which button?).

## Employee profile and global setup (28 December 2026)

| Item | What was wrong | Status |
|---|---|---|
| Reporting To | Choosing "HR Manager" in onboarding was never saved, and the profile showed "Company Admin" instead | Ready for testing |
| Reporting To | Editing someone from the Employees list erased their manager | Ready for testing |
| Bank name | A list of UAE banks, with "Emirates NBD" filled in by default | Ready for testing: now a text box |
| One-country fields | Emirates ID, WPS, UAE defaults, and Indian-only phone numbers | Ready for testing |

## Demo company screen check (28 December 2026)

| Item | What was wrong | Status |
|---|---|---|
| New company | Employees could not request leave or corrections until the backend was restarted | Ready for testing |
| New company | It started with no leave types | Ready for testing |
| Dashboard chart | Holidays, approved leave, own days off and days before joining were shown as "Missing" | Ready for testing |
| Dashboard | People on long leave were not counted in "On Leave Today" | Ready for testing |
| HR dashboard | The punch box stayed on "Clocked Out" after HR recorded a punch on another page | Ready for testing |
| Dashboards | The punch box always said "Standard Shift" | Ready for testing |
| Leave Taken report | Showed 0 days allocated and left when there was no "Annual" leave type | Ready for testing |
| Login | Text typed very early could be cleared | Ready for testing |
| Notice period | Login was blocked as soon as offboarding started. It now lasts until the final working day, or until HR ticks "System Access Revoked" | Ready for testing |
| Offboarding | Starting one failed for a Super Admin working inside a company | Ready for testing |
| Sign in | Every restart of the API switched off logins of people on leave or serving notice | Ready for testing |
| Punch | Clock In, Break and Clock Out are back on the HR and employee dashboards | Ready for testing |
| Punch | "Direct Punch" skipped the face check. It is removed, and the server now checks the face, and the location when an office is set | Ready for testing |
| Kiosk | "Scan Now" punched the first person in the list when no face matched; "Enter Code" needed no face | Ready for testing |
| Face ID | Employees could replace their registered face. Only HR can now | Ready for testing |
| Passwords | The eye icon did not change between shown and hidden | Ready for testing |
| Companies | No way to resend a failed invitation or see why it failed | Ready for testing |
| Speed | The API opened a new database connection for every query and did not compress replies | Ready for testing |
| Speed | The first page load downloaded the whole face scanner, and browsers kept nothing between visits | Ready for testing |
| Security | Editing the saved role in the browser changed the menus and pages. The role now comes only from the signed token | Ready for testing |
| Search | Search boxes only looked through rows already loaded in the browser. They now search on the server | Ready for testing |
| Employees and Leave | Lists stopped at 100 rows, so later rows could not be seen or found | Ready for testing |
| Super Admin | The "Active" button suspended the company. Status is now a label and the button says Suspend or Activate | Ready for testing |
| Super Admin | Dashboard and Company page showed the database and the action buttons differently | Ready for testing |
| Super Admin | Delete was in the details popup, the empty message was off centre, and the Administrators card was not needed | Ready for testing |
| Tasks and Performance | Unfinished employee pages, not in the menu | Open |
