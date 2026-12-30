# HRMS

Multi-company HR system: employees, onboarding, attendance, shifts, leave, holidays, payroll, documents and offboarding.

- **Backend:** ASP.NET Core (.NET 10), EF Core, SQL Server. See [backend/README.md](backend/README.md)
- **Frontend:** Angular 22. See [frontend/README.md](frontend/README.md)
- **Data:** one main database lists the companies, and each company has its own separate database

## What you need

- .NET SDK 10
- Node.js and npm
- SQL Server (Express or LocalDB)

## Run it on your computer

1. Copy `.env.example` to `.env` and fill in the four database connections and `JWT_KEY` (at least 32 characters). Point the connections at your **local** SQL Server, never the live one. `.env` is not saved to git.
2. Start the backend from the project folder:

   ```powershell
   dotnet run --project backend/src/Hrms.Api
   ```

   The first start creates the databases and the sample data.
3. In a second terminal, start the frontend:

   ```powershell
   npm --prefix frontend install
   ```

   ```powershell
   npm --prefix frontend start
   ```

4. Open <http://localhost:4200>.

| What | Address |
|---|---|
| App | <http://localhost:4200> |
| API | <http://localhost:5096> |
| API docs (off in production) | <http://localhost:5096/swagger> |
| Health check | <http://localhost:5096/health> |

The sample logins are set in `backend/src/Hrms.Infrastructure/Seed/DbSeeder.cs`. Change them before any real use.

## Roles

| Role | Can do |
|---|---|
| Super Admin | Create, suspend and manage companies |
| Company Admin | Everything inside their own company, including settings and permissions |
| HR Manager | Employees, attendance, leave, payroll and documents, but not settings |
| Employee | Their own profile, punches, leave requests and payslips |

Company Admins can change what each role sees under role permissions.

## How the main flows work

- **New company:** Super Admin creates it, its database is made, and its admin sets a password from an activation link. If email is off, the link is shown to the Super Admin. The company starts with Casual, Sick and Unpaid leave, which can be changed.
- **Attendance:** employees punch in and out. The shift decides late marks and week-offs. Missed punches are fixed with a correction request that HR approves, or a manual entry by HR.
- **Leave:** an employee's request waits for approval. Leave that HR enters for someone is approved straight away.
- **Leaving:** people serving notice keep their login until the end of their final working day, then it stops by itself. HR can end it sooner by ticking "System Access Revoked".
- **Punching:** needs a live face scan, checked by the server, and being inside the office radius when an office location is set. HR can record punches by hand. `FaceRecognition:EnforceOnPunch` in `appsettings.json` turns this on or off.
- **Payroll:** can be run once the month is over. Unpaid leave and absences lower the pay. Bank details are free text, so any country works.

## Demo company

A local "Demo Company" (code `DEMO`) can be used for manual testing. It has 17 employees who joined on 28 October 2026: full-time, part-time, contract and intern, including people on long leave, serving notice, resigned, left, terminated and inactive. It also has attendance, leave, corrections and documents. It exists only in the database of the computer it was made on. The logins are in `docs/demo-company-logins.md` there, which is kept out of git.

## Location data

The Country, State and City lists contain data from the [Countries States Cities Database](https://github.com/dr5hn/countries-states-cities-database), licensed under the [Open Database License (ODbL) 1.0](https://opendatacommons.org/licenses/odbl/1-0/). They come from the package `@countrystatecity/countries-browser` 3.0.2 and are downloaded by the browser from `cdn.jsdelivr.net` when an address form is open. If that address is blocked, the fields can be typed. Nothing is copied into the database except the names and codes picked for an address.

## Known limits

- Shifts can't run past midnight.
- The employee Tasks and Performance pages are unfinished and are not in the menu.

## Checks

```powershell
dotnet build backend/Hrms.sln
```

```powershell
dotnet test backend/Hrms.sln --no-build
```

```powershell
npm --prefix frontend run build -- --configuration=development
```

Stop the backend before building, because a running backend locks its files. Tests never use the live database.

Bugs and their status are in [docs/hrms-bugs.md](docs/hrms-bugs.md).
