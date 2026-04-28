using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using task6_2.DTOs;

namespace task6_2.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AppointmentsController : ControllerBase
{
    private readonly string _connectionString;

    public AppointmentsController(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("Database");
        if (string.IsNullOrWhiteSpace(_connectionString))
            throw new InvalidOperationException("Missing connection string 'Database'");
    }

  
    // GET: /api/appointments

    [HttpGet]
    public async Task<IActionResult> GetAppointments(
        [FromQuery] string? status,
        [FromQuery] string? patientLastName)
    {
        var result = new List<AppointmentListDto>();

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var command = new SqlCommand(@"
            SELECT 
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                p.FirstName + ' ' + p.LastName AS PatientFullName,
                p.Email
            FROM Appointments a
            JOIN Patients p ON p.IdPatient = a.IdPatient
            WHERE (@Status IS NULL OR a.Status = @Status)
              AND (@LastName IS NULL OR p.LastName = @LastName)
            ORDER BY a.AppointmentDate
        ", connection);

        command.Parameters.Add("@Status", SqlDbType.NVarChar).Value =
            (object?)status ?? DBNull.Value;

        command.Parameters.Add("@LastName", SqlDbType.NVarChar).Value =
            (object?)patientLastName ?? DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            result.Add(new AppointmentListDto
            {
                IdAppointment = reader.GetInt32(0),
                AppointmentDate = reader.GetDateTime(1),
                Status = reader.GetString(2),
                Reason = reader.GetString(3),
                PatientFullName = reader.GetString(4),
                PatientEmail = reader.GetString(5)
            });
        }

        return Ok(result);
    }

 
    // GET: /api/appointments/{id}

    [HttpGet("{id}")]
    public async Task<IActionResult> GetAppointment(int id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var command = new SqlCommand(@"
            SELECT 
                a.IdAppointment,
                a.AppointmentDate,
                a.Status,
                a.Reason,
                p.FirstName + ' ' + p.LastName,
                p.Email,
                p.Phone,
                d.FirstName + ' ' + d.LastName,
                d.LicenseNumber,
                a.InternalNotes,
                a.CreatedAt
            FROM Appointments a
            JOIN Patients p ON p.IdPatient = a.IdPatient
            JOIN Doctors d ON d.IdDoctor = a.IdDoctor
            WHERE a.IdAppointment = @Id
        ", connection);

        command.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await using var reader = await command.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return NotFound(new ErrorResponseDto
            {
                Message = "Appointment not found"
            });
        }

        var dto = new AppointmentDetailsDto
        {
            IdAppointment = reader.GetInt32(0),
            AppointmentDate = reader.GetDateTime(1),
            Status = reader.GetString(2),
            Reason = reader.GetString(3),
            PatientFullName = reader.GetString(4),
            PatientEmail = reader.GetString(5),
            PatientPhone = reader.GetString(6),
            DoctorName = reader.GetString(7),
            DoctorLicenseNumber = reader.GetString(8),
            InternalNotes = reader.IsDBNull(9) ? null : reader.GetString(9),
            CreatedAt = reader.GetDateTime(10)
        };

        return Ok(dto);
    }

   
    // POST: /api/appointments
  
    [HttpPost]
    public async Task<IActionResult> Create(CreateAppointmentRequestDto request)
    {
        if (request.AppointmentDate < DateTime.Now)
        {
            return BadRequest(new ErrorResponseDto
            {
                Message = "Appointment date cannot be in the past"
            });
        }

        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 250)
        {
            return BadRequest(new ErrorResponseDto
            {
                Message = "Reason is invalid"
            });
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // Check doctor conflict
        var conflictCmd = new SqlCommand(@"
            SELECT COUNT(1)
            FROM Appointments
            WHERE IdDoctor = @IdDoctor
              AND AppointmentDate = @Date
              AND Status = 'Scheduled'
        ", connection);

        conflictCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        conflictCmd.Parameters.Add("@Date", SqlDbType.DateTime).Value = request.AppointmentDate;

        var conflict = (int)await conflictCmd.ExecuteScalarAsync();

        if (conflict > 0)
        {
            return Conflict(new ErrorResponseDto
            {
                Message = "Doctor already has an appointment at this time"
            });
        }

        var insertCmd = new SqlCommand(@"
            INSERT INTO Appointments 
                (IdPatient, IdDoctor, AppointmentDate, Status, Reason)
            VALUES 
                (@IdPatient, @IdDoctor, @Date, 'Scheduled', @Reason);

            SELECT SCOPE_IDENTITY();
        ", connection);

        insertCmd.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        insertCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        insertCmd.Parameters.Add("@Date", SqlDbType.DateTime).Value = request.AppointmentDate;
        insertCmd.Parameters.Add("@Reason", SqlDbType.NVarChar).Value = request.Reason;

        var newId = Convert.ToInt32(await insertCmd.ExecuteScalarAsync());

        return Created($"/api/appointments/{newId}", null);
    }

   
    // PUT: /api/appointments/{id}
   
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, UpdateAppointmentRequestDto request)
    {
        var allowedStatuses = new[] { "Scheduled", "Completed", "Cancelled" };

        if (!allowedStatuses.Contains(request.Status))
        {
            return BadRequest(new ErrorResponseDto
            {
                Message = "Invalid status"
            });
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        // Check existing
        var checkCmd = new SqlCommand(@"
            SELECT Status, AppointmentDate 
            FROM Appointments 
            WHERE IdAppointment = @Id
        ", connection);

        checkCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await using var reader = await checkCmd.ExecuteReaderAsync();

        if (!await reader.ReadAsync())
        {
            return NotFound(new ErrorResponseDto
            {
                Message = "Appointment not found"
            });
        }

        var currentStatus = reader.GetString(0);
        var currentDate = reader.GetDateTime(1);

        await reader.CloseAsync();

        if (currentStatus == "Completed" && request.AppointmentDate != currentDate)
        {
            return Conflict(new ErrorResponseDto
            {
                Message = "Cannot change date of completed appointment"
            });
        }

        // Check conflict if date changed
        if (request.AppointmentDate != currentDate)
        {
            var conflictCmd = new SqlCommand(@"
                SELECT COUNT(1)
                FROM Appointments
                WHERE IdDoctor = @IdDoctor
                  AND AppointmentDate = @Date
                  AND IdAppointment != @Id
                  AND Status = 'Scheduled'
            ", connection);

            conflictCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
            conflictCmd.Parameters.Add("@Date", SqlDbType.DateTime).Value = request.AppointmentDate;
            conflictCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

            var conflict = (int)await conflictCmd.ExecuteScalarAsync();

            if (conflict > 0)
            {
                return Conflict(new ErrorResponseDto
                {
                    Message = "Doctor has conflict at this time"
                });
            }
        }

        var updateCmd = new SqlCommand(@"
            UPDATE Appointments
            SET IdPatient = @IdPatient,
                IdDoctor = @IdDoctor,
                AppointmentDate = @Date,
                Status = @Status,
                Reason = @Reason,
                InternalNotes = @Notes
            WHERE IdAppointment = @Id
        ", connection);

        updateCmd.Parameters.Add("@IdPatient", SqlDbType.Int).Value = request.IdPatient;
        updateCmd.Parameters.Add("@IdDoctor", SqlDbType.Int).Value = request.IdDoctor;
        updateCmd.Parameters.Add("@Date", SqlDbType.DateTime).Value = request.AppointmentDate;
        updateCmd.Parameters.Add("@Status", SqlDbType.NVarChar).Value = request.Status;
        updateCmd.Parameters.Add("@Reason", SqlDbType.NVarChar).Value = request.Reason;
        updateCmd.Parameters.Add("@Notes", SqlDbType.NVarChar).Value =
            (object?)request.InternalNotes ?? DBNull.Value;
        updateCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await updateCmd.ExecuteNonQueryAsync();

        return Ok();
    }

  
    // DELETE: /api/appointments/{id}
  
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync();

        var checkCmd = new SqlCommand(@"
            SELECT Status FROM Appointments WHERE IdAppointment = @Id
        ", connection);

        checkCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        var status = (string?)await checkCmd.ExecuteScalarAsync();

        if (status == null)
        {
            return NotFound(new ErrorResponseDto
            {
                Message = "Appointment not found"
            });
        }

        if (status == "Completed")
        {
            return Conflict(new ErrorResponseDto
            {
                Message = "Cannot delete completed appointment"
            });
        }

        var deleteCmd = new SqlCommand(@"
            DELETE FROM Appointments WHERE IdAppointment = @Id
        ", connection);

        deleteCmd.Parameters.Add("@Id", SqlDbType.Int).Value = id;

        await deleteCmd.ExecuteNonQueryAsync();

        return NoContent();
    }
}
