using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace iucs.readernest.domain.Migrations
{
    /// <inheritdoc />
    public partial class QuizQuestionClassSession : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "class_session_id",
                table: "quiz_questions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_quiz_questions_class_session_id",
                table: "quiz_questions",
                column: "class_session_id");

            migrationBuilder.AddForeignKey(
                name: "fk_quiz_questions_class_sessions_class_session_id",
                table: "quiz_questions",
                column: "class_session_id",
                principalTable: "class_sessions",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_quiz_questions_class_sessions_class_session_id",
                table: "quiz_questions");

            migrationBuilder.DropIndex(
                name: "ix_quiz_questions_class_session_id",
                table: "quiz_questions");

            migrationBuilder.DropColumn(
                name: "class_session_id",
                table: "quiz_questions");
        }
    }
}
