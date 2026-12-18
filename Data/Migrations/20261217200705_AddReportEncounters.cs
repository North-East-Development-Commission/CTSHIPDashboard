using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CTSHIPDashboard.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReportEncounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportEncounters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    HmoId = table.Column<int>(type: "int", nullable: false),
                    ProviderId = table.Column<int>(type: "int", nullable: false),
                    EnrolleeId = table.Column<int>(type: "int", nullable: false),
                    UploadId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowNumber = table.Column<int>(type: "int", nullable: true),
                    EncounterLevel = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    State = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    LGA = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EnrollmentNumber = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    VisitDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ChiefComplaint = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Diagnosis = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    TreatmentGiven = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReasonForEncounter = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ServiceSetting = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ServicesProvided = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    PatientOutcome = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Medicines = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MedicineDosages = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MedicineQuantities = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReferralHospital = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReferralReason = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReferralPriority = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReferralReference = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportEncounters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportEncounters_BulkEncounterUploads_UploadId",
                        column: x => x.UploadId,
                        principalTable: "BulkEncounterUploads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportEncounters_Enrollees_EnrolleeId",
                        column: x => x.EnrolleeId,
                        principalTable: "Enrollees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportEncounters_Hmos_HmoId",
                        column: x => x.HmoId,
                        principalTable: "Hmos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportEncounters_Providers_ProviderId",
                        column: x => x.ProviderId,
                        principalTable: "Providers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportEncounterService",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReportEncounterId = table.Column<int>(type: "int", nullable: false),
                    ServiceName = table.Column<string>(type: "nvarchar(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportEncounterService", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReportEncounterService_ReportEncounters_ReportEncounterId",
                        column: x => x.ReportEncounterId,
                        principalTable: "ReportEncounters",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportEncounters_EnrolleeId_VisitDate",
                table: "ReportEncounters",
                columns: new[] { "EnrolleeId", "VisitDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportEncounters_HmoId_VisitDate",
                table: "ReportEncounters",
                columns: new[] { "HmoId", "VisitDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportEncounters_ProviderId_VisitDate",
                table: "ReportEncounters",
                columns: new[] { "ProviderId", "VisitDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ReportEncounters_UploadId_RowNumber",
                table: "ReportEncounters",
                columns: new[] { "UploadId", "RowNumber" },
                unique: true,
                filter: "[UploadId] IS NOT NULL AND [RowNumber] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ReportEncounterService_ReportEncounterId",
                table: "ReportEncounterService",
                column: "ReportEncounterId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportEncounterService");

            migrationBuilder.DropTable(
                name: "ReportEncounters");
        }
    }
}
