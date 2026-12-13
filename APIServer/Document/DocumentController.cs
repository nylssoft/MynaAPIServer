/*
    Myna API Server
    Copyright (C) 2021 Niels Stockfleth

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU General Public License as published by
    the Free Software Foundation, either version 3 of the License, or
    (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/
using APIServer.PwdMan;
using APIServer.PwdMan.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Collections.Generic;

namespace APIServer.Document
{
    [ApiController]
    public class DocumentController : ControllerBase
    {
        public IDocumentService DocumentService { get; }

        public IPwdManService PwdManService { get; set; }

        public DocumentController(IDocumentService documentService, IPwdManService pwdManService)
        {
            DocumentService = documentService;
            PwdManService = pwdManService;
        }

        [HttpPost]
        [Route("api/document/volume")]
        public IActionResult CreateVolume([FromBody]string name)
        {
            if (string.IsNullOrEmpty(name)) throw new MissingParameterException();
            if (name?.Trim().Length > Limits.MAX_DOCUMENT_TITLE) throw new InputValueTooLargeException();
            return new JsonResult(DocumentService.CreateVolume(PwdManService, GetToken(), name));
        }

        [HttpGet]
        [Route("api/document/items")]
        public IActionResult GetItems()
        {
            return new JsonResult(DocumentService.GetItems(PwdManService, GetToken(), null));
        }

        [HttpGet]
        [Route("api/document/items/{id}")]
        public IActionResult GetItems(long id)
        {
            return new JsonResult(DocumentService.GetItems(PwdManService, GetToken(), id));
        }

        [HttpDelete]
        [Route("api/document/items/{id}")]
        public IActionResult DeleteItems(long id, [FromBody] List<long> delIds)
        {
            return new JsonResult(DocumentService.DeleteItems(PwdManService, GetToken(), id, delIds));
        }

        [HttpPut]
        [Route("api/document/items/{id}")]
        public IActionResult MoveItems(long id, [FromBody] List<long> moveIds)
        {
            return new JsonResult(DocumentService.MoveItems(PwdManService, GetToken(), id, moveIds));
        }

        [HttpPut]
        [Route("api/document/item/{id}")]
        public IActionResult RenameItem(long id, [FromBody] string name)
        {
            if (string.IsNullOrEmpty(name)) throw new MissingParameterException();
            if (name?.Trim().Length > Limits.MAX_DOCUMENT_TITLE) throw new InputValueTooLargeException();
            return new JsonResult(DocumentService.RenameItem(PwdManService, GetToken(), id, name));
        }

        [HttpPut]
        [Route("api/document/folder/{id}/accessrole")]
        public IActionResult SetFolderAccessRole(long id, [FromBody] string accessRole)
        {
            if (accessRole?.Length > Limits.MAX_ROLE_NAME) throw new InputValueTooLargeException();
            return new JsonResult(DocumentService.SetFolderAccessRole(PwdManService, GetToken(), id, accessRole));
        }

        [HttpPost]
        [Route("api/document/upload/{id}")]
        public IActionResult UploadDocument(long id, [FromForm(Name = "document-file")] IFormFile formFile, [FromForm(Name = "overwrite")] bool overwrite)
        {
            return UploadDocumentCore(id, formFile, overwrite, false, false, null);
        }

        [HttpPost]
        [Route("api/document/create-markdown/{id}")]
        public IActionResult CreateMarkdown(long id, [FromForm(Name = "document-file")] IFormFile formFile, [FromForm(Name = "markdown-encrypted")] bool markdownEncrypted, [FromForm(Name = "markdown-access-role")] string markdownAccessRole)
        {
            return UploadDocumentCore(id, formFile, false, true, markdownEncrypted, markdownAccessRole);
        }

        private IActionResult UploadDocumentCore(long id, IFormFile formFile, bool overwrite, bool createMarkdown, bool markdownEncrypted, string markdownAccessRole)
        {
            if (formFile == null) throw new MissingParameterException();
            if (string.IsNullOrEmpty(formFile.FileName)) throw new MissingParameterException();
            if (formFile.Length > Limits.MAX_DOCUMENT_UPLOAD) throw new FileTooLargeException();
            if (formFile.Length <= 0 && !createMarkdown) throw new InvalidParameterException();
            if (createMarkdown && (overwrite || !ValidMarkdownName(formFile.FileName))) throw new InvalidParameterException();
            if (createMarkdown && formFile.Length > 4 * 1024 * 1024 + 28) throw new FileTooLargeException();
            if (formFile.FileName?.Trim().Length > Limits.MAX_DOCUMENT_TITLE) throw new InputValueTooLargeException();
            using var stream = formFile.OpenReadStream();
            return new JsonResult(DocumentService.UploadDocument(PwdManService, GetToken(), id, formFile.FileName, stream, overwrite, createMarkdown, markdownEncrypted, markdownAccessRole));
        }

        private static bool ValidMarkdownName(string name)
        {
            name = name.Trim();
            return name.Length > 3 && name.Substring(0, name.Length - 3).Trim().Length > 0 && name.EndsWith(".md", System.StringComparison.Ordinal) &&
                name.IndexOfAny(new[] { '/', '\\' }) < 0 && !System.Linq.Enumerable.Any(name, char.IsControl);
        }

        [HttpPut]
        [Route("api/document/updatemarkdown/{id}")]
        public IActionResult UpdateMarkdown(long id, [FromBody] string markdown)
        {
            if (markdown == null) throw new MissingParameterException();
            if (markdown.Length > 1024 * 1024) throw new FileTooLargeException();
            return new JsonResult(DocumentService.UpdateMarkdown(PwdManService, GetToken(), id, markdown));
        }

        [HttpPut]
        [Route("api/document/updatemarkdown-encrypted/{id}")]
        public IActionResult UpdateEncryptedMarkdown(long id, [FromForm(Name = "document-file")] IFormFile formFile)
        {
            if (formFile == null) throw new MissingParameterException();
            if (formFile.Length < 28) throw new InvalidParameterException();
            if (formFile.Length > 4 * 1024 * 1024 + 28) throw new FileTooLargeException();
            using var stream = formFile.OpenReadStream();
            return new JsonResult(DocumentService.UpdateEncryptedMarkdown(PwdManService, GetToken(), id, stream));
        }

        [HttpGet]
        [Route("api/document/download/{id}")]
        public IActionResult DownloadDocument(long id)
        {
            var result = DocumentService.DownloadDocument(PwdManService, GetToken(), id);
            return File(result.Stream, result.ContentType, result.FileName);
        }

        [HttpPost]
        [Route("api/document/folder/{id}")]
        public IActionResult AddFolder(long id, [FromBody] string name)
        {
            if (string.IsNullOrEmpty(name)) throw new InvalidUsernameException();
            if (name?.Trim().Length > Limits.MAX_DOCUMENT_TITLE) throw new InputValueTooLargeException();
            return new JsonResult(DocumentService.AddFolder(PwdManService, GetToken(), id, name));
        }

        [HttpPut]
        [Route("api/contacts")]
        public IActionResult SetContacts([FromBody] string encodedContent)
        {
            if (string.IsNullOrEmpty(encodedContent)) throw new MissingParameterException();
            if (encodedContent?.Length > Limits.MAX_CONTACTS_CONTENT) throw new InputValueTooLargeException();
            return new JsonResult(DocumentService.SetContacts(PwdManService, GetToken(), encodedContent));
        }

        [HttpGet]
        [Route("api/contacts")]
        public IActionResult GetContacts()
        {
            return new JsonResult(DocumentService.GetContacts(PwdManService, GetToken()));
        }

        [HttpDelete]
        [Route("api/contacts")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        public IActionResult DeleteContacts([FromBody] SecureAccountModel request)
        {
            if (request == null || string.IsNullOrEmpty(request.Password)) throw new MissingParameterException();
            if (request.Password.Length > Limits.MAX_PASSWORD) throw new InputValueTooLargeException();
            return new JsonResult(PwdManService.ExecuteConfirmedDataDeletion(GetToken(), request.Password, HttpContext.Connection.RemoteIpAddress.ToString(),
                () => DocumentService.DeleteContacts(PwdManService, GetToken())));
        }

        // --- private

        private string GetToken()
        {
            return HttpContext.Request.Headers["token"];
        }
    }
}
