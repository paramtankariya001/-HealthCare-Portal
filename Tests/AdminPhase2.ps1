param(
    [string]$BaseUrl = 'http://localhost:5068',
    [string]$ConnectionString = 'Server=(localdb)\mssqllocaldb;Database=HealthCarePortalDB;Integrated Security=True;TrustServerCertificate=True',
    [string]$AdminUsername = 'admin',
    [string]$AdminPassword = 'admin'
)
# Run against the running application. Mutations are limited to a unique fixture graph.
# Cleanup deletes only that graph, even when a test throws. No schema changes or packages.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$tag = 'PH2_' + [Guid]::NewGuid().ToString('N').Substring(0, 12)
$results = [Collections.Generic.List[object]]::new()
$connection = [Data.SqlClient.SqlConnection]::new($ConnectionString)
$connection.Open()
function Sql([string]$text, [hashtable]$values = @{}) {
    $command = $connection.CreateCommand(); $command.CommandText = $text
    [void]$command.Parameters.AddWithValue('@Tag', $tag)
    foreach ($key in $values.Keys) { [void]$command.Parameters.AddWithValue('@' + $key, $values[$key]) }
    try { $value = $command.ExecuteScalar(); if ($value -isnot [DBNull]) { return $value } }
    finally { $command.Dispose() }
}
function Check([string]$name, [bool]$passed, [string]$detail = '') {
    $result = [ordered]@{ Test = $name; Result = $(if ($passed) { 'PASS' } else { 'FAIL' }) }
    if (!$passed -and $detail) { $result['Detail'] = $detail }
    $results.Add([pscustomobject]$result)
}
function NewClient {
    $handler = [Net.Http.HttpClientHandler]::new(); $handler.AllowAutoRedirect = $false
    return [pscustomobject]@{ Handler = $handler; Http = [Net.Http.HttpClient]::new($handler) }
}
function Request($client, [string]$path, [hashtable]$data = $null) {
    if ($null -eq $data) { $response = $client.Http.GetAsync($BaseUrl + $path).GetAwaiter().GetResult() }
    else {
        $fields = [Collections.Generic.Dictionary[string,string]]::new()
        foreach ($key in $data.Keys) { $fields.Add($key, [string]$data[$key]) }
        $content = [Net.Http.FormUrlEncodedContent]::new($fields)
        $response = $client.Http.PostAsync($BaseUrl + $path, $content).GetAwaiter().GetResult()
        $content.Dispose()
    }
    $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $token = [regex]::Match($body, 'name="__RequestVerificationToken" type="hidden" value="([^"]+)"').Groups[1].Value
    $value = [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $body; Token = $token; Location = [string]$response.Headers.Location; Cache = [string]$response.Headers.CacheControl }
    $response.Dispose(); return $value
}
function Login($client, [string]$username, [string]$password) {
    $page = Request $client '/Account/Login'
    return Request $client '/Account/Login' @{ Username = $username; Password = $password; __RequestVerificationToken = $page.Token }
}
function Post($client, [string]$path, [hashtable]$data, [string]$tokenPage = '/Admin/Dashboard') {
    $page = Request $client $tokenPage
    $data['__RequestVerificationToken'] = $page.Token
    return Request $client $path $data
}
$admin = NewClient
$patientClient = NewClient
$doctorClient = NewClient
$receptionClient = NewClient
$baseline = @{}
foreach ($table in @('Users','Patients','Doctors','Receptionists','Departments','Specializations','DoctorSchedules','Appointments','Consultations','MedicalRecords','Prescriptions','PrescriptionItems','MedicalTests','MedicalTestReports','Bills','BillItems','Payments','Notifications','AuditLogs')) {
    $baseline[$table] = Sql ("SELECT CONCAT(COUNT_BIG(*),':',CHECKSUM_AGG(BINARY_CHECKSUM(*))) FROM dbo." + $table)
}
try {
    $preflight = Request $admin '/Account/Login'
    if ($preflight.Status -in @(307,308) -and $preflight.Location.StartsWith('https://')) {
        $BaseUrl = ([uri]$preflight.Location).GetLeftPart([UriPartial]::Authority)
    }
    foreach ($module in @('Dashboard','Doctors','Patients','Receptionists','Departments','Specializations','Schedules','Appointments','MedicalRecords','Prescriptions','MedicalTests','Billing','Payments','Invoices','Reports','Notifications','AuditLogs','Profile','Settings')) {
        $response = Request $admin "/Admin/$module"
        Check "Anonymous blocked: $module" ($response.Status -eq 302 -and $response.Location.StartsWith('/Account/Login'))
    }
    $response = Login $admin $AdminUsername $AdminPassword
    if ($response.Location -ne '/Admin/Dashboard') { throw 'Existing Admin credentials did not authenticate.' }
    Check 'Admin login / dashboard redirect' ($response.Status -eq 302)
    foreach ($module in @('Dashboard','Doctors','Patients','Receptionists','Departments','Specializations','Schedules','Appointments','MedicalRecords','Prescriptions','MedicalTests','Billing','Payments','Invoices','Reports','Notifications','AuditLogs','Profile','Settings','Reports?page=Doctors','Reports?page=Patients','Reports?page=Revenue','Reports?page=Billing')) {
        $response = Request $admin "/Admin/$module"
        if ($module -eq 'Profile' -and $response.Location -eq '/Account/Profile') {
            $response = Request $admin $response.Location
        }
        Check "Admin navigation: $module" ($response.Status -eq 200 -and $response.Body -notmatch 'realistic mock|saved in this demo|HC-3092')
    }
    $dashboard = Request $admin '/Admin/Dashboard'
    $counts = @{ Doctors = 'Doctors'; Patients = 'Patients'; Receptionists = 'Receptionists'; Appointments = 'Appointments'; Bills = 'Bills' }
    foreach ($key in $counts.Keys) {
        $actual = Sql ('SELECT COUNT(*) FROM dbo.' + $counts[$key])
        Check "Dashboard database count: $key" ($dashboard.Body.Contains("data-stat=`"$key`">$actual</strong>"))
    }
    $actual = Sql "SELECT ISNULL(SUM(Amount),0) FROM dbo.Payments WHERE PaymentStatus='Successful'"
    Check 'Dashboard paid revenue from SQL' ($dashboard.Body.Contains(([decimal]$actual).ToString('N2')))
    $response = Request $admin '/Admin/Patients?search=no_such_patient_phase2'
    Check 'Patient search empty state' ($response.Status -eq 200 -and $response.Body.Contains('No records found.'))
    Check 'Invalid report name rejected' ((Request $admin '/Admin/Reports?page=Invalid').Status -eq 404)
    Check 'Invalid module page rejected' ((Request $admin '/Admin/Patients?page=../../Account/Login').Status -eq 404)
    Check 'Invalid date rejected' ((Request $admin '/Admin/Appointments?date=invalid').Status -eq 400)
    $response = Request $admin '/Admin/Reports?page=Revenue&fromDate=2026-12-31&toDate=2026-01-01'
    Check 'Reversed report range rejected' ($response.Status -eq 302)
    $response = Request $admin '/Admin/Reports?page=Appointments&fromDate=1900-01-01&toDate=1900-01-02'
    Check 'Report empty date filter' ($response.Status -eq 200 -and $response.Body -match 'No appointment|No records|No data')
    Check 'Create requires anti-forgery' ((Request $admin '/Admin/Departments/Create' @{ Name = $tag }).Status -eq 400)

    $department = @{ Name = $tag; Description = 'Temporary verification department'; IsActive = 'true' }
    $response = Post $admin '/Admin/Departments/Create' $department '/Admin/Departments/Create'
    $departmentId = Sql 'SELECT DepartmentId FROM dbo.Departments WHERE DepartmentName=@Tag'
    if (!$departmentId) { throw "Department fixture creation failed ($($response.Status)): $($response.Body -replace '<[^>]+>',' ' | Select-Object -First 1)" }
    Check 'Department create persisted' ($response.Status -eq 302)
    $response = Post $admin '/Admin/Departments/Create' $department '/Admin/Departments/Create'
    Check 'Duplicate department rejected' ($response.Status -eq 200 -and $response.Body.Contains('already exists'))
    $department.Description = 'Updated verification department'
    $response = Post $admin "/Admin/Departments/Edit/$departmentId" $department "/Admin/Departments/Edit/$departmentId"
    Check 'Department edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT Description FROM dbo.Departments WHERE DepartmentId=@Id' @{Id=$departmentId}) -eq $department.Description)
    $response = Post $admin '/Admin/Departments/Create' @{ Name = ' '; IsActive = 'true' } '/Admin/Departments/Create'
    Check 'Blank department rejected' ($response.Status -eq 200 -and $response.Body.Contains('Name is required'))

    $specialization = @{ Name = $tag; DepartmentId = $departmentId; Description = 'Temporary specialization'; IsActive = 'true' }
    $response = Post $admin '/Admin/Specializations/Create' $specialization '/Admin/Specializations/Create'
    $specializationId = Sql 'SELECT SpecializationId FROM dbo.Specializations WHERE SpecializationName=@Tag'
    if (!$specializationId) { throw 'Specialization fixture creation failed.' }
    Check 'Specialization create persisted' ($response.Status -eq 302)
    $response = Post $admin '/Admin/Specializations/Create' $specialization '/Admin/Specializations/Create'
    Check 'Duplicate specialization rejected' ($response.Status -eq 200 -and $response.Body.Contains('already exists'))
    $specialization.Description = 'Edited specialization'
    $response = Post $admin "/Admin/Specializations/Edit/$specializationId" $specialization "/Admin/Specializations/Edit/$specializationId"
    Check 'Specialization edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT Description FROM dbo.Specializations WHERE SpecializationId=@Id' @{Id=$specializationId}) -eq $specialization.Description)
    $response = Post $admin "/Admin/Departments/Delete/$departmentId" @{} '/Admin/Departments'
    Check 'Referenced department deletion rejected' ($response.Status -eq 302 -and (Sql 'SELECT COUNT(*) FROM dbo.Departments WHERE DepartmentId=@Id' @{Id=$departmentId}) -eq 1)

    $doctor = @{ DoctorCode = $tag; FirstName = 'PhaseTwo'; LastName = 'Doctor'; Gender = 'Other'; DateOfBirth = '1985-01-01'; Phone = '9876543210'; Email = "$tag.doctor@example.test"; Qualification = 'MBBS'; DepartmentId = $departmentId; SpecializationId = $specializationId; ExperienceYears = '5'; ConsultationFee = '350'; Password = 'Verify@123' }
    $response = Post $admin '/Admin/Doctors/Create' $doctor '/Admin/Doctors/Create'
    $doctorId = Sql 'SELECT DoctorId FROM dbo.Doctors WHERE DoctorCode=@Tag'
    if (!$doctorId) { throw 'Doctor fixture creation failed.' }
    $doctorUser = Sql 'SELECT Username FROM dbo.Users WHERE Email=@Email' @{Email=$doctor.Email}
    Check 'Doctor create persisted' ($response.Status -eq 302)
    $response = Post $admin '/Admin/Doctors/Create' $doctor '/Admin/Doctors/Create'
    Check 'Duplicate doctor rejected' ($response.Status -eq 200 -and $response.Body.Contains('already exists'))
    $doctor.FirstName = 'EditedDoctor'
    $doctor.DateOfBirth = '1986-02-02'
    $response = Post $admin "/Admin/Doctors/Edit/$doctorId" $doctor "/Admin/Doctors/Edit/$doctorId"
    Check 'Doctor edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT FirstName FROM dbo.Doctors WHERE DoctorId=@Id' @{Id=$doctorId}) -eq 'EditedDoctor')
    Check 'Doctor birth date edit persisted' ((Sql 'SELECT CONVERT(varchar(10),DateOfBirth,23) FROM dbo.Doctors WHERE DoctorId=@Id' @{Id=$doctorId}) -eq '1986-02-02')
    $response = Post $admin "/Admin/Specializations/Delete/$specializationId" @{} '/Admin/Specializations'
    Check 'Referenced specialization deletion rejected' ($response.Status -eq 302 -and (Sql 'SELECT COUNT(*) FROM dbo.Specializations WHERE SpecializationId=@Id' @{Id=$specializationId}) -eq 1)
    $response = Post $admin "/Admin/Doctors/Deactivate/$doctorId" @{} '/Admin/Doctors'
    Check 'Doctor deactivation updates account' ((Sql 'SELECT CONVERT(int,d.IsActive)+CONVERT(int,u.IsActive) FROM dbo.Doctors d JOIN dbo.Users u ON u.UserId=d.UserId WHERE d.DoctorId=@Id' @{Id=$doctorId}) -eq 0)
    $response = Login $doctorClient $doctorUser 'Verify@123'
    Check 'Inactive doctor login rejected' ($response.Status -eq 200 -and $response.Body.Contains('inactive'))
    $null = Post $admin "/Admin/Doctors/Activate/$doctorId" @{} '/Admin/Doctors'
    $response = Login $doctorClient $doctorUser 'Verify@123'
    Check 'Activated doctor login' ($response.Location -eq '/Doctor/Dashboard')
    Check 'Created doctor dashboard' ((Request $doctorClient '/Doctor/Dashboard').Status -eq 200)
    $null = Post $admin "/Admin/Doctors/Deactivate/$doctorId" @{} '/Admin/Doctors'
    Check 'Doctor deactivation revokes existing session' ((Request $doctorClient '/Doctor/Dashboard').Location.StartsWith('/Account/Login'))
    $null = Post $admin "/Admin/Doctors/Activate/$doctorId" @{} '/Admin/Doctors'
    $null = Login $doctorClient $doctorUser 'Verify@123'
    $response = Request $admin "/Admin/Doctors?search=$tag&departmentId=$departmentId&status=Active"
    Check 'Doctor search and filters' ($response.Status -eq 200 -and $response.Body.Contains($tag) -and $response.Body.Contains('EditedDoctor'))
    $invalidDoctor = $doctor.Clone(); $invalidDoctor.SpecializationId = 0
    $response = Post $admin '/Admin/Doctors/Create' $invalidDoctor '/Admin/Doctors/Create'
    Check 'Doctor invalid specialization rejected' ($response.Status -eq 200 -and $response.Body.Contains('Select an active specialization'))

    $receptionist = @{ EmployeeCode = $tag; Username = "$tag.rec"; FirstName = 'PhaseTwo'; LastName = 'Receptionist'; Gender = 'Female'; Phone = '9876543211'; Email = "$tag.rec@example.test"; JoiningDate = '2026-01-01'; Password = 'Verify@123' }
    $response = Post $admin '/Admin/Receptionists/Create' $receptionist '/Admin/Receptionists/Create'
    $receptionistId = Sql 'SELECT ReceptionistId FROM dbo.Receptionists WHERE EmployeeCode=@Tag'
    if (!$receptionistId) { throw 'Receptionist fixture creation failed.' }
    Check 'Receptionist create persisted' ($response.Status -eq 302)
    $response = Post $admin '/Admin/Receptionists/Create' $receptionist '/Admin/Receptionists/Create'
    Check 'Duplicate receptionist rejected' ($response.Status -eq 200 -and $response.Body.Contains('already exists'))
    $receptionist.FirstName = 'EditedReceptionist'
    $response = Post $admin "/Admin/Receptionists/Edit/$receptionistId" $receptionist "/Admin/Receptionists/Edit/$receptionistId"
    Check 'Receptionist edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT FirstName FROM dbo.Receptionists WHERE ReceptionistId=@Id' @{Id=$receptionistId}) -eq 'EditedReceptionist')
    $null = Post $admin "/Admin/Receptionists/Deactivate/$receptionistId" @{} '/Admin/Receptionists'
    Check 'Receptionist deactivation updates account' ((Sql 'SELECT CONVERT(int,r.IsActive)+CONVERT(int,u.IsActive) FROM dbo.Receptionists r JOIN dbo.Users u ON u.UserId=r.UserId WHERE r.ReceptionistId=@Id' @{Id=$receptionistId}) -eq 0)
    Check 'Inactive receptionist login rejected' ((Login $receptionClient $receptionist.Username 'Verify@123').Status -eq 200)
    $null = Post $admin "/Admin/Receptionists/Activate/$receptionistId" @{} '/Admin/Receptionists'
    Check 'Activated receptionist login' ((Login $receptionClient $receptionist.Username 'Verify@123').Location -eq '/Receptionist/Dashboard')
    Check 'Created receptionist dashboard' ((Request $receptionClient '/Receptionist/Dashboard').Status -eq 200)
    $null = Post $admin "/Admin/Receptionists/Deactivate/$receptionistId" @{} '/Admin/Receptionists'
    Check 'Receptionist deactivation revokes existing session' ((Request $receptionClient '/Receptionist/Dashboard').Location.StartsWith('/Account/Login'))
    $null = Post $admin "/Admin/Receptionists/Activate/$receptionistId" @{} '/Admin/Receptionists'
    $null = Login $receptionClient $receptionist.Username 'Verify@123'
    $response = Request $admin "/Admin/Receptionists?search=$tag&status=Active"
    Check 'Receptionist search/status filter' ($response.Status -eq 200 -and $response.Body.Contains('EditedReceptionist'))

    $registration = @{ Username = "$tag.patient"; Email = "$tag.patient@example.test"; FirstName = 'PhaseTwo'; LastName = 'Patient'; Gender = 'Male'; DOB = '1990-01-01'; Phone = '9876543212'; Password = 'Verify@123'; ConfirmPassword = 'Verify@123' }
    $response = Post $admin '/Account/Register' $registration '/Account/Register'
    $patientId = Sql 'SELECT p.PatientId FROM dbo.Patients p JOIN dbo.Users u ON u.UserId=p.UserId WHERE u.Username=@Username' @{Username=$registration.Username}
    if (!$patientId) { throw 'Temporary patient registration failed.' }
    $patientUserId = Sql 'SELECT UserId FROM dbo.Patients WHERE PatientId=@Id' @{Id=$patientId}
    $patient = @{ FirstName = 'EditedPatient'; LastName = 'Patient'; Gender = 'Male'; DateOfBirth = '1990-01-01'; Phone = '9876543212'; Email = $registration.Email; BloodGroup = 'O+'; Address = 'Temporary address' }
    $response = Post $admin "/Admin/Patients/Edit/$patientId" $patient "/Admin/Patients/Edit/$patientId"
    Check 'Patient edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT FirstName FROM dbo.Patients WHERE PatientId=@Id' @{Id=$patientId}) -eq 'EditedPatient')
    $invalidPatient = $patient.Clone(); $invalidPatient.DateOfBirth = '2999-01-01'
    $response = Post $admin "/Admin/Patients/Edit/$patientId" $invalidPatient "/Admin/Patients/Edit/$patientId"
    Check 'Future patient DOB rejected' ($response.Status -eq 200 -and $response.Body.Contains('valid date of birth'))
    Check 'Patient search/status filter' ((Request $admin "/Admin/Patients?search=$tag&status=Active").Body.Contains('EditedPatient'))

    $date = [DateTime]::Today.AddDays(7); $day = (([int]$date.DayOfWeek + 6) % 7) + 1
    $schedule = @{ DoctorId = $doctorId; DayOfWeek = $day; StartTime = '09:00'; EndTime = '12:00'; BreakStartTime = '10:00'; BreakEndTime = '10:30'; SlotDurationMinutes = 30; IsActive = 'true' }
    $response = Post $admin '/Admin/Schedules/Create' $schedule '/Admin/Schedules/Create'
    $scheduleId = Sql 'SELECT ScheduleId FROM dbo.DoctorSchedules WHERE DoctorId=@Id' @{Id=$doctorId}
    if (!$scheduleId) { throw 'Schedule fixture creation failed.' }
    Check 'Schedule create persisted' ($response.Status -eq 302)
    $response = Post $admin '/Admin/Schedules/Create' $schedule '/Admin/Schedules/Create'
    Check 'Overlapping schedule rejected' ($response.Status -eq 200 -and $response.Body.Contains('overlaps'))
    $schedule.EndTime = '13:00'
    $response = Post $admin "/Admin/Schedules/Edit/$scheduleId" $schedule "/Admin/Schedules/Edit/$scheduleId"
    Check 'Schedule edit persisted' ($response.Status -eq 302 -and (Sql 'SELECT CONVERT(varchar(5),EndTime,108) FROM dbo.DoctorSchedules WHERE ScheduleId=@Id' @{Id=$scheduleId}) -eq '13:00')
    Check 'Registered patient login' ((Login $patientClient $registration.Username 'Verify@123').Location -eq '/Patient/Dashboard')
    Check 'Created patient dashboard' ((Request $patientClient '/Patient/Dashboard').Status -eq 200)
    $booking = @{ DoctorId = $doctorId; DepartmentId = $departmentId; AppointmentDate = $date.ToString('yyyy-MM-dd'); StartTime = '09:00'; EndTime = '09:30'; Reason = $tag }
    $response = Post $patientClient '/Patient/BookAppointment' $booking '/Patient/BookAppointment'
    $appointmentId = Sql 'SELECT AppointmentId FROM dbo.Appointments WHERE PatientId=@Patient AND DoctorId=@Doctor AND ReasonForVisit=@Tag' @{Patient=$patientId;Doctor=$doctorId}
    if (!$appointmentId) { throw 'Existing patient booking workflow failed with Admin-created doctor/schedule.' }
    Check 'Existing patient booking with Admin schedule' ($response.Status -eq 302)
    $appointmentCode = Sql 'SELECT AppointmentCode FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}
    $response = Request $doctorClient '/Doctor/Appointments'
    Check 'Doctor sees booking after Admin setup' ($response.Status -eq 200 -and $response.Body.Contains($appointmentCode))
    $response = Request $receptionClient ("/Receptionist/Appointments?date=" + $date.ToString('yyyy-MM-dd'))
    Check 'Receptionist sees booking after Admin setup' ($response.Status -eq 200 -and $response.Body.Contains($appointmentCode))
    $response = Request $receptionClient ("/Receptionist/DoctorAvailability?doctorId=$doctorId&date=" + $date.ToString('yyyy-MM-dd'))
    Check 'Receptionist availability after Admin schedule' ($response.Status -eq 200 -and $response.Body.Contains('EditedDoctor')) 'Existing Receptionist/DoctorAvailability view renders the mock _ReceptionistPage instead of the controller data. Outside Admin scope; left unchanged.'
    $response = Post $patientClient '/Patient/BookAppointment' $booking '/Patient/BookAppointment'
    Check 'Conflicting booking rejected' ($response.Status -eq 200 -and (Sql 'SELECT COUNT(*) FROM dbo.Appointments WHERE PatientId=@Patient AND DoctorId=@Doctor' @{Patient=$patientId;Doctor=$doctorId}) -eq 1)
    $brokenSchedule = $schedule.Clone(); $brokenSchedule.StartTime = '09:30'
    $response = Post $admin "/Admin/Schedules/Edit/$scheduleId" $brokenSchedule "/Admin/Schedules/Edit/$scheduleId"
    Check 'Schedule cannot orphan booked appointment' ($response.Status -eq 200 -and (Sql 'SELECT CONVERT(varchar(5),StartTime,108) FROM dbo.DoctorSchedules WHERE ScheduleId=@Id' @{Id=$scheduleId}) -eq '09:00')
    $response = Request $admin "/Admin/Appointments?search=$tag&doctorId=$doctorId&status=Pending&date=$($date.ToString('yyyy-MM-dd'))"
    Check 'Appointment patient/doctor/date/status filters' ($response.Status -eq 200 -and $response.Body.Contains($tag))
    $response = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Completed';expectedStatus='Pending'} "/Admin/Appointments/Details/$appointmentId"
    Check 'Invalid appointment transition rejected' ((Sql 'SELECT AppointmentStatus FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 'Pending')
    $null = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Confirmed';expectedStatus='Pending'} "/Admin/Appointments/Details/$appointmentId"
    Check 'Valid appointment transition persisted' ((Sql 'SELECT AppointmentStatus FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 'Confirmed')
    $null = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Cancelled';expectedStatus='Pending'} "/Admin/Appointments/Details/$appointmentId"
    Check 'Stale appointment status rejected' ((Sql 'SELECT AppointmentStatus FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 'Confirmed')
    $null = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Checked-In';expectedStatus='Confirmed'} "/Admin/Appointments/Details/$appointmentId"
    Check 'Future appointment check-in rejected' ((Sql 'SELECT AppointmentStatus FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 'Confirmed')

    # Create read-only clinical and financial fixtures, all belonging to this temporary graph.
    $recordId = Sql "INSERT dbo.MedicalRecords(PatientId,DoctorId,RecordType,RecordTitle,Description,RecordDate) VALUES(@Patient,@Doctor,'Other',@Tag,'History must be preserved',GETDATE()); SELECT CONVERT(bigint,SCOPE_IDENTITY());" @{Patient=$patientId;Doctor=$doctorId}
    $prescriptionId = Sql "INSERT dbo.Prescriptions(PrescriptionCode,PatientId,DoctorId,Diagnosis) VALUES(@Tag,@Patient,@Doctor,'Temporary diagnosis'); DECLARE @Id bigint=SCOPE_IDENTITY(); INSERT dbo.PrescriptionItems(PrescriptionId,MedicineName,Dosage) VALUES(@Id,'Temporary medicine','Test dosage'); SELECT @Id;" @{Patient=$patientId;Doctor=$doctorId}
    $testId = Sql "INSERT dbo.MedicalTests(TestCode,PatientId,DoctorId,TestName,TestDate) VALUES(@Tag,@Patient,@Doctor,'Temporary test',GETDATE()); DECLARE @Id bigint=SCOPE_IDENTITY(); INSERT dbo.MedicalTestReports(MedicalTestId,ReportTitle,ResultSummary) VALUES(@Id,@Tag,'Temporary result'); SELECT @Id;" @{Patient=$patientId;Doctor=$doctorId}
    $billId = Sql "INSERT dbo.Bills(InvoiceNumber,PatientId,DoctorId,Subtotal,GrandTotal,PaymentStatus) VALUES(@Tag,@Patient,@Doctor,350,350,'Paid'); DECLARE @Id bigint=SCOPE_IDENTITY(); INSERT dbo.BillItems(BillId,ServiceName,Quantity,UnitPrice) VALUES(@Id,'Temporary consultation',1,350); INSERT dbo.Payments(TransactionCode,BillId,PatientId,Amount,PaymentMethod) VALUES(@Tag,@Id,@Patient,350,'Cash'); SELECT @Id;" @{Patient=$patientId;Doctor=$doctorId}
    foreach($entry in @(@('Patients',$patientId),@('Doctors',$doctorId),@('Receptionists',$receptionistId),@('MedicalRecords',$recordId),@('Prescriptions',$prescriptionId),@('MedicalTests',$testId),@('Billing',$billId),@('Invoices',$billId),@('Appointments',$appointmentId))) {
        $response = Request $admin "/Admin/$($entry[0])/Details/$($entry[1])"
        Check "Real details: $($entry[0])" ($response.Status -eq 200 -and $response.Body.Contains('Logout'))
    }
    $patient.FirstName = 'HistoryPreserved'
    $null = Post $admin "/Admin/Patients/Edit/$patientId" $patient "/Admin/Patients/Edit/$patientId"
    Check 'Patient update preserves history' ((Sql 'SELECT Description FROM dbo.MedicalRecords WHERE MedicalRecordId=@Id' @{Id=$recordId}) -eq 'History must be preserved' -and (Sql 'SELECT COUNT(*) FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 1)
    $response = Request $admin "/Admin/Invoices/Details/$billId"
    Check 'Invoice items/payment details from SQL' ($response.Body.Contains('Temporary consultation') -and $response.Body.Contains($tag) -and $response.Body.Contains('350.00'))
    $response = Request $admin '/Admin/Reports?page=Revenue&fromDate=1900-01-01&toDate=1900-01-02'
    Check 'Revenue report date filter' ($response.Status -eq 200 -and $response.Body -notmatch '350\.00')
    $response = Post $admin '/Admin/Notifications/Create' @{ UserId=$patientUserId;Title=$tag;Message='Temporary verification notification';NotificationType='System' } '/Admin/Notifications/Create'
    $notificationId = Sql 'SELECT NotificationId FROM dbo.Notifications WHERE Title=@Tag'
    Check 'Notification persisted' ($response.Status -eq 302 -and $notificationId -gt 0)
    Check 'Recipient receives Admin notification' ((Request $patientClient '/Patient/Notifications').Body.Contains($tag))
    $null = Post $admin "/Admin/Notifications/Read/$notificationId" @{} '/Admin/Notifications'
    Check 'Admin cannot mark another user notification read' ((Sql 'SELECT CONVERT(int,IsRead) FROM dbo.Notifications WHERE NotificationId=@Id' @{Id=$notificationId}) -eq 0)
    $adminUserId = Sql 'SELECT UserId FROM dbo.Users WHERE Username=@Username' @{Username=$AdminUsername}
    $null = Post $admin '/Admin/Notifications/Create' @{UserId=$adminUserId;Title=$tag;Message='Temporary Admin read test';NotificationType='System'} '/Admin/Notifications/Create'
    $ownNotification = Sql 'SELECT NotificationId FROM dbo.Notifications WHERE Title=@Tag AND UserId=@Id' @{Id=$adminUserId}
    $null = Post $admin "/Admin/Notifications/Read/$ownNotification" @{} '/Admin/Notifications'
    $response = Request $admin '/Admin/Notifications'
    Check 'Admin marks own notification read with success' ((Sql 'SELECT CONVERT(int,IsRead) FROM dbo.Notifications WHERE NotificationId=@Id' @{Id=$ownNotification}) -eq 1 -and $response.Body.Contains('Notification marked as read.'))

    foreach($roleClient in @(@('Doctor',$doctorClient),@('Patient',$patientClient),@('Receptionist',$receptionClient))) {
        foreach($path in @('/Admin/Dashboard','/Admin/Patients','/Admin/MedicalRecords','/Admin/Prescriptions','/Admin/Billing','/Admin/Departments/Create')) {
            $response = Request $roleClient[1] $path
            Check "$($roleClient[0]) blocked: $path" ($response.Status -eq 302 -and $response.Location -eq '/Account/AccessDenied')
        }
        $response = Post $roleClient[1] '/Admin/Departments/Create' @{Name=($tag+'_unauthorized')} '/Account/Login'
        Check "$($roleClient[0]) Admin mutation blocked" ($response.Status -eq 302 -and $response.Location -eq '/Account/AccessDenied')
    }
    $duplicateEmail = $doctor.Clone(); $duplicateEmail.Email = $receptionist.Email; $duplicateEmail.FirstName = 'MustRollback'
    $response = Post $admin "/Admin/Doctors/Edit/$doctorId" $duplicateEmail "/Admin/Doctors/Edit/$doctorId"
    Check 'Duplicate doctor update rolls back all fields' ($response.Status -eq 200 -and (Sql 'SELECT FirstName FROM dbo.Doctors WHERE DoctorId=@Id' @{Id=$doctorId}) -eq 'EditedDoctor')
    foreach($entry in @(@('Admin',$admin),@('Doctor',$doctorClient),@('Patient',$patientClient),@('Receptionist',$receptionClient))) {
        $client=$entry[1];$role=$entry[0]
        $page = Request $client "/$role/Dashboard"
        $cookie = $client.Handler.CookieContainer.GetCookieHeader([uri]$BaseUrl)
        Check "$role authenticated no-cache" ($page.Cache.Contains('no-store'))
        Check "$role POST logout requires anti-forgery" ((Request $client '/Account/Logout' @{}).Status -eq 400)
        Check "$role GET logout rejected" ((Request $client '/Account/Logout').Status -eq 405)
        $response = Request $client '/Account/Logout' @{__RequestVerificationToken=$page.Token}
        Check "$role logout/Login redirect" ($response.Status -eq 302 -and $response.Location -eq '/Account/Login')
        Check "$role session cookie removed" ($null -eq $client.Handler.CookieContainer.GetCookies([uri]$BaseUrl)['.AspNetCore.Session'])
        $client.Handler.CookieContainer.SetCookies([uri]$BaseUrl,$cookie.Replace('; ',','))
        $response = Request $client "/$role/Dashboard"
        Check "$role old session rejected" ($response.Status -eq 302 -and $response.Location.StartsWith('/Account/Login'))
    }
    $response = Login $admin $AdminUsername 'invalid-password'
    Check 'Invalid credentials rejected' ($response.Status -eq 200 -and $response.Body.Contains('Invalid credentials'))
    $null = Login $admin $AdminUsername $AdminPassword
    $response = Login $admin $doctorUser 'Verify@123'
    Check 'Different account login replaces Admin identity' ($response.Location -eq '/Doctor/Dashboard' -and (Request $admin '/Admin/Dashboard').Location -eq '/Account/AccessDenied')
    $null = Login $admin $AdminUsername $AdminPassword
    $null = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Cancelled';expectedStatus='Confirmed'} "/Admin/Appointments/Details/$appointmentId"
    $null = Post $admin "/Admin/Appointments/Status/$appointmentId" @{status='Confirmed';expectedStatus='Cancelled'} "/Admin/Appointments/Details/$appointmentId"
    Check 'Terminal appointment cannot be reopened' ((Sql 'SELECT AppointmentStatus FROM dbo.Appointments WHERE AppointmentId=@Id' @{Id=$appointmentId}) -eq 'Cancelled')

    # An unreferenced second master record verifies the actual delete endpoints.
    $deleteName = $tag + '_del'
    $null = Post $admin '/Admin/Departments/Create' @{Name=$deleteName;IsActive='true'} '/Admin/Departments/Create'
    $deleteDepartmentId = Sql 'SELECT DepartmentId FROM dbo.Departments WHERE DepartmentName=@Name' @{Name=$deleteName}
    $null = Post $admin '/Admin/Specializations/Create' @{Name=$deleteName;DepartmentId=$deleteDepartmentId;IsActive='true'} '/Admin/Specializations/Create'
    $deleteSpecializationId = Sql 'SELECT SpecializationId FROM dbo.Specializations WHERE SpecializationName=@Name' @{Name=$deleteName}
    $null = Post $admin "/Admin/Specializations/Delete/$deleteSpecializationId" @{} '/Admin/Specializations'
    Check 'Unreferenced specialization deleted' ((Sql 'SELECT COUNT(*) FROM dbo.Specializations WHERE SpecializationId=@Id' @{Id=$deleteSpecializationId}) -eq 0)
    $null = Post $admin "/Admin/Departments/Delete/$deleteDepartmentId" @{} '/Admin/Departments'
    Check 'Unreferenced department deleted' ((Sql 'SELECT COUNT(*) FROM dbo.Departments WHERE DepartmentId=@Id' @{Id=$deleteDepartmentId}) -eq 0)
}
catch { $results.Add([pscustomobject]@{Test='Execution exception';Result='FAIL';Detail=$_.Exception.Message}); Write-Warning $_.ScriptStackTrace }
finally {
    # Exact prefix guard and joins ensure no unrelated account or record is selected.
    $null = Sql @'
SET XACT_ABORT ON; BEGIN TRANSACTION;
DECLARE @Users TABLE(Id int); INSERT @Users SELECT UserId FROM dbo.Users WHERE Username IN (LOWER(@Tag),@Tag+'.rec',@Tag+'.patient');
DECLARE @Patients TABLE(Id int); INSERT @Patients SELECT PatientId FROM dbo.Patients WHERE UserId IN (SELECT Id FROM @Users);
DECLARE @Doctors TABLE(Id int); INSERT @Doctors SELECT DoctorId FROM dbo.Doctors WHERE DoctorCode=@Tag;
DELETE FROM dbo.Payments WHERE TransactionCode=@Tag;
DELETE FROM dbo.BillItems WHERE BillId IN (SELECT BillId FROM dbo.Bills WHERE InvoiceNumber=@Tag);
DELETE FROM dbo.Bills WHERE InvoiceNumber=@Tag;
DELETE FROM dbo.MedicalTestReports WHERE MedicalTestId IN (SELECT MedicalTestId FROM dbo.MedicalTests WHERE TestCode=@Tag);
DELETE FROM dbo.MedicalTests WHERE TestCode=@Tag;
DELETE FROM dbo.PrescriptionItems WHERE PrescriptionId IN (SELECT PrescriptionId FROM dbo.Prescriptions WHERE PrescriptionCode=@Tag);
DELETE FROM dbo.Prescriptions WHERE PrescriptionCode=@Tag;
DELETE FROM dbo.MedicalRecords WHERE RecordTitle=@Tag;
DELETE FROM dbo.Notifications WHERE Title=@Tag OR UserId IN (SELECT Id FROM @Users);
DELETE FROM dbo.Appointments WHERE PatientId IN (SELECT Id FROM @Patients) AND DoctorId IN (SELECT Id FROM @Doctors);
DELETE FROM dbo.DoctorSchedules WHERE DoctorId IN (SELECT Id FROM @Doctors);
DELETE FROM dbo.Doctors WHERE DoctorCode=@Tag;
DELETE FROM dbo.Receptionists WHERE EmployeeCode=@Tag;
DELETE FROM dbo.Patients WHERE PatientId IN (SELECT Id FROM @Patients);
DELETE FROM dbo.Users WHERE UserId IN (SELECT Id FROM @Users);
DELETE FROM dbo.Specializations WHERE SpecializationName IN (@Tag,@Tag+'_del');
DELETE FROM dbo.Departments WHERE DepartmentName IN (@Tag,@Tag+'_del',@Tag+'_unauthorized');
COMMIT;
'@
    Check 'Temporary fixture cleanup' ((Sql "SELECT (SELECT COUNT(*) FROM dbo.Users WHERE Email LIKE @Tag+'%')+(SELECT COUNT(*) FROM dbo.Departments WHERE DepartmentName LIKE @Tag+'%')+(SELECT COUNT(*) FROM dbo.Doctors WHERE DoctorCode=@Tag)") -eq 0)
    foreach ($table in $baseline.Keys) {
        $after = Sql ("SELECT CONCAT(COUNT_BIG(*),':',CHECKSUM_AGG(BINARY_CHECKSUM(*))) FROM dbo." + $table)
        Check "Existing records unchanged: $table" ($after -eq $baseline[$table])
    }
    foreach($client in @($admin,$patientClient,$doctorClient,$receptionClient)) { $client.Http.Dispose(); $client.Handler.Dispose() }
    $connection.Dispose()
}
$results | ConvertTo-Json -Depth 4
if (@($results | Where-Object Result -eq 'FAIL').Count -gt 0) { exit 1 }
