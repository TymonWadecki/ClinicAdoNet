using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using ClinicAdoNet.DTOs;
using System.Data;

namespace ClinicAdoNet.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AppointmentsController : ControllerBase
{
    private readonly IConfiguration _configuration;

    public AppointmentsController(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    [HttpGet]
    public async Task<IActionResult> GetAppointments([FromQuery] string? status, [FromQuery] string? patientLastName)
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection");
        var appointments = new List<AppointmentListDto>();

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        var query = @"
            SELECT 
                a.IdAppointment, 
                a.AppointmentDate, 
                a.Status, 
                a.Reason, 
                p.FirstName + ' ' + p.LastName AS PatientFullName, 
                p.Email AS PatientEmail
            FROM Appointments a
            JOIN Patients p ON p.IdPatient = a.IdPatient
            WHERE (@Status IS NULL OR a.Status = @Status)
              AND (@PatientLastName IS NULL OR p.LastName = @PatientLastName)
            ORDER BY a.AppointmentDate;";

        await using var command = new SqlCommand(query, connection);

        command.Parameters.AddWithValue("@Status", (object?)status ?? DBNull.Value);
        command.Parameters.AddWithValue("@PatientLastName", (object?)patientLastName ?? DBNull.Value);

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            appointments.Add(new AppointmentListDto
            {
                IdAppointment = reader.GetInt32(reader.GetOrdinal("IdAppointment")),
                AppointmentDate = reader.GetDateTime(reader.GetOrdinal("AppointmentDate")),
                Status = reader.GetString(reader.GetOrdinal("Status")),
                Reason = reader.GetString(reader.GetOrdinal("Reason")),
                PatientFullName = reader.GetString(reader.GetOrdinal("PatientFullName")),
                PatientEmail = reader.GetString(reader.GetOrdinal("PatientEmail"))
            });
        }

        return Ok(appointments);
    }
    [HttpPost]
    public async Task<IActionResult> CreateAppointment([FromBody] CreateAppointmentRequestDto request)
    {
     
        if (request.AppointmentDate < DateTime.Now)
        {
            return BadRequest("Termin wizyty nie może być w przeszłości.");
        }

        var connectionString = _configuration.GetConnectionString("DefaultConnection");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        var checkPatientQuery = "SELECT COUNT(1) FROM Patients WHERE IdPatient = @IdPatient AND IsActive = 1;";
        await using var checkPatientCmd = new SqlCommand(checkPatientQuery, connection);
        checkPatientCmd.Parameters.AddWithValue("@IdPatient", request.IdPatient);
        
        var patientExists = (int)await checkPatientCmd.ExecuteScalarAsync() > 0;
        if (!patientExists) return BadRequest("Pacjent nie istnieje lub jest nieaktywny.");

        var checkDoctorQuery = "SELECT COUNT(1) FROM Doctors WHERE IdDoctor = @IdDoctor AND IsActive = 1;";
        await using var checkDoctorCmd = new SqlCommand(checkDoctorQuery, connection);
        checkDoctorCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        
        var doctorExists = (int)await checkDoctorCmd.ExecuteScalarAsync() > 0;
        if (!doctorExists) return BadRequest("Lekarz nie istnieje lub jest nieaktywny.");

        var checkConflictQuery = @"
            SELECT COUNT(1) FROM Appointments 
            WHERE IdDoctor = @IdDoctor AND AppointmentDate = @AppointmentDate;";
        await using var checkConflictCmd = new SqlCommand(checkConflictQuery, connection);
        checkConflictCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        checkConflictCmd.Parameters.AddWithValue("@AppointmentDate", request.AppointmentDate);
        
        var conflictExists = (int)await checkConflictCmd.ExecuteScalarAsync() > 0;
        if (conflictExists) return Conflict("Lekarz ma już zaplanowaną wizytę w tym terminie.");

      
        var insertQuery = @"
            INSERT INTO Appointments (IdPatient, IdDoctor, AppointmentDate, Status, Reason)
            VALUES (@IdPatient, @IdDoctor, @AppointmentDate, 'Scheduled', @Reason);
            
            -- Poniższa komenda od razu zwraca ID nowo utworzonego wiersza
            SELECT SCOPE_IDENTITY();";
            
        await using var insertCmd = new SqlCommand(insertQuery, connection);
        insertCmd.Parameters.AddWithValue("@IdPatient", request.IdPatient);
        insertCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        insertCmd.Parameters.AddWithValue("@AppointmentDate", request.AppointmentDate);
        insertCmd.Parameters.AddWithValue("@Reason", request.Reason);

      
        var newId = Convert.ToInt32(await insertCmd.ExecuteScalarAsync());

        return Created($"/api/appointments/{newId}", new { id = newId });
    }
    [HttpPut("{idAppointment}")]
    public async Task<IActionResult> UpdateAppointment(int idAppointment, [FromBody] UpdateAppointmentRequestDto request)
    {
        
        var validStatuses = new[] { "Scheduled", "Completed", "Cancelled" };
        if (!validStatuses.Contains(request.Status))
        {
            return BadRequest("Nieprawidłowy status. Dozwolone to: Scheduled, Completed, Cancelled.");
        }

        var connectionString = _configuration.GetConnectionString("DefaultConnection");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        
        var getAppQuery = "SELECT Status, AppointmentDate FROM Appointments WHERE IdAppointment = @IdAppointment;";
        await using var getAppCmd = new SqlCommand(getAppQuery, connection);
        getAppCmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
        
        string currentStatus = string.Empty;
        DateTime currentAppointmentDate = DateTime.MinValue;
        
       
        await using (var reader = await getAppCmd.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync())
            {
                return NotFound($"Wizyta o ID {idAppointment} nie istnieje.");
            }
            currentStatus = reader.GetString(reader.GetOrdinal("Status"));
            currentAppointmentDate = reader.GetDateTime(reader.GetOrdinal("AppointmentDate"));
        }

       
        if (currentStatus == "Completed" && currentAppointmentDate != request.AppointmentDate)
        {
            return BadRequest("Nie można zmienić terminu wizyty, która ma już status Completed.");
        }

       
        var checkPatientQuery = "SELECT COUNT(1) FROM Patients WHERE IdPatient = @IdPatient AND IsActive = 1;";
        await using var checkPatientCmd = new SqlCommand(checkPatientQuery, connection);
        checkPatientCmd.Parameters.AddWithValue("@IdPatient", request.IdPatient);
        if ((int)await checkPatientCmd.ExecuteScalarAsync() == 0)
            return BadRequest("Pacjent nie istnieje lub jest nieaktywny.");

      
        var checkDoctorQuery = "SELECT COUNT(1) FROM Doctors WHERE IdDoctor = @IdDoctor AND IsActive = 1;";
        await using var checkDoctorCmd = new SqlCommand(checkDoctorQuery, connection);
        checkDoctorCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        if ((int)await checkDoctorCmd.ExecuteScalarAsync() == 0)
            return BadRequest("Lekarz nie istnieje lub jest nieaktywny.");

        
        var checkConflictQuery = @"
            SELECT COUNT(1) FROM Appointments 
            WHERE IdDoctor = @IdDoctor 
              AND AppointmentDate = @AppointmentDate 
              AND IdAppointment != @IdAppointment;";
        await using var checkConflictCmd = new SqlCommand(checkConflictQuery, connection);
        checkConflictCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        checkConflictCmd.Parameters.AddWithValue("@AppointmentDate", request.AppointmentDate);
        checkConflictCmd.Parameters.AddWithValue("@IdAppointment", idAppointment);
        
        if ((int)await checkConflictCmd.ExecuteScalarAsync() > 0)
            return Conflict("Lekarz ma już zaplanowaną inną wizytę w dokładnie tym terminie.");

        
        var updateQuery = @"
            UPDATE Appointments 
            SET IdPatient = @IdPatient, 
                IdDoctor = @IdDoctor, 
                AppointmentDate = @AppointmentDate, 
                Status = @Status, 
                Reason = @Reason, 
                InternalNotes = @InternalNotes
            WHERE IdAppointment = @IdAppointment;";
            
        await using var updateCmd = new SqlCommand(updateQuery, connection);
        updateCmd.Parameters.AddWithValue("@IdPatient", request.IdPatient);
        updateCmd.Parameters.AddWithValue("@IdDoctor", request.IdDoctor);
        updateCmd.Parameters.AddWithValue("@AppointmentDate", request.AppointmentDate);
        updateCmd.Parameters.AddWithValue("@Status", request.Status);
        updateCmd.Parameters.AddWithValue("@Reason", request.Reason);
        
      
        updateCmd.Parameters.AddWithValue("@InternalNotes", (object?)request.InternalNotes ?? DBNull.Value);
        updateCmd.Parameters.AddWithValue("@IdAppointment", idAppointment);

       
        await updateCmd.ExecuteNonQueryAsync();

        return Ok(new { message = "Pomyślnie zaktualizowano wizytę!" });
    }
    [HttpDelete("{idAppointment}")]
    public async Task<IActionResult> DeleteAppointment(int idAppointment)
    {
        var connectionString = _configuration.GetConnectionString("DefaultConnection");
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

      
        var checkQuery = "SELECT Status FROM Appointments WHERE IdAppointment = @IdAppointment;";
        await using var checkCmd = new SqlCommand(checkQuery, connection);
        checkCmd.Parameters.AddWithValue("@IdAppointment", idAppointment);

       
        var statusObj = await checkCmd.ExecuteScalarAsync();
        
        
        if (statusObj == null)
        {
            return NotFound($"Wizyta o ID {idAppointment} nie została znaleziona.");
        }

        string currentStatus = statusObj.ToString()!;

      
        if (currentStatus == "Completed")
        {
            return Conflict("Nie można usunąć wizyty, która została już zakończona (status Completed).");
        }

        var deleteQuery = "DELETE FROM Appointments WHERE IdAppointment = @IdAppointment;";
        await using var deleteCmd = new SqlCommand(deleteQuery, connection);
        deleteCmd.Parameters.AddWithValue("@IdAppointment", idAppointment);

        await deleteCmd.ExecuteNonQueryAsync();

        return NoContent();
    }
}